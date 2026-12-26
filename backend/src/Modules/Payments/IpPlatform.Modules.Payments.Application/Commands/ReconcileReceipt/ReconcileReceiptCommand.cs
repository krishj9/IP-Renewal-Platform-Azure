using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.Services;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.ReconcileReceipt;

public sealed record ReconcileReceiptCommand(
    Guid TenantId,
    Guid RenewalOrderId,
    Guid? PtoTransactionId,
    string ExternalReceiptReference,
    Money ActualPtoFee,
    Money ActualAgentFee,
    byte[]? ReceiptPdfBytes,
    string? ReceiptFileName,
    Guid? ExistingReceiptDocumentId,
    bool AllowFeeVariance,
    string ActorId) : IRequest<RenewalOrderDto>;

public sealed class ReconcileReceiptCommandHandler(
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository,
    IRenewalInvoiceRepository invoiceRepository,
    IFileStorageService fileStorageService,
    IDocumentAttachmentRecorder documentRecorder,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork)
    : IRequestHandler<ReconcileReceiptCommand, RenewalOrderDto>
{
    public async Task<RenewalOrderDto> Handle(ReconcileReceiptCommand command, CancellationToken ct)
    {
        var order = await orderRepository.GetByIdAsync(command.RenewalOrderId, command.TenantId, ct);
        if (order is null)
        {
            throw new DomainException("RENEWAL_ORDER_NOT_FOUND", "Renewal order was not found for this tenant.", httpStatusCode: 404);
        }

        if (order.Status == RenewalOrderStatus.CONFIRMED_PAID)
        {
            var existingTxs = await transactionRepository.ListByOrderIdsAsync(command.TenantId, [order.Id], ct);
            return order.ToDto(existingTxs.Select(t => t.ToDto()).ToList());
        }

        var tx = command.PtoTransactionId.HasValue
            ? await transactionRepository.GetByIdAsync(command.PtoTransactionId.Value, command.TenantId, ct)
            : await transactionRepository.GetLatestByOrderIdAsync(order.Id, command.TenantId, ct);

        var nowUtc = DateTimeOffset.UtcNow;

        // Fee variance check (unless Ops explicitly approved variance)
        var quotedPassThrough = order.QuotedPtoFee + order.QuotedAgentFee;
        var actualPassThrough = command.ActualPtoFee + command.ActualAgentFee;
        if (!command.AllowFeeVariance && FeeScheduleCalculator.ExceedsTolerance(quotedPassThrough, actualPassThrough))
        {
            var delta = actualPassThrough.AmountMinorUnits - quotedPassThrough.AmountMinorUnits;
            var reason = $"Actual pass-through fee ({actualPassThrough.AmountMinorUnits} {actualPassThrough.Currency}) differs from quoted ({quotedPassThrough.AmountMinorUnits} {quotedPassThrough.Currency}) by {delta} minor units, exceeding tolerance.";

            tx?.MarkFeeVariance(command.ExternalReceiptReference, command.ActualPtoFee, command.ActualAgentFee, reason);
            order.MarkException(reason, command.ActualPtoFee, command.ActualAgentFee, nowUtc);

            await unitOfWork.EnqueueAsync(new PaymentExceptionRaisedIntegrationEvent(
                Guid.CreateVersion7(),
                command.TenantId,
                order.Id,
                tx?.Id,
                order.Channel.ToString(),
                "FEE_VARIANCE",
                order.DueDate,
                $"Fee variance on {order.JurisdictionCode} {order.WindowLabel}",
                reason,
                nowUtc), ct);

            await unitOfWork.SaveChangesAsync(ct);

            await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                command.TenantId,
                order.Id,
                tx?.Id,
                order.Channel.ToString(),
                "FEE_VARIANCE",
                order.DueDate,
                $"Fee variance on {order.JurisdictionCode} {order.WindowLabel}",
                reason), ct);

            var failedTxs = await transactionRepository.ListByOrderIdsAsync(command.TenantId, [order.Id], ct);
            return order.ToDto(failedTxs.Select(t => t.ToDto()).ToList());
        }

        // Resolve or store official Receipt PDF in Blob Storage (Azurite locally / Azure Blob in AKS)
        Guid receiptDocumentId;
        if (command.ExistingReceiptDocumentId is { } existingDocId && existingDocId != Guid.Empty)
        {
            var exists = await documentRecorder.ExistsAsync(existingDocId, command.TenantId, ct);
            if (!exists)
            {
                throw new DomainException(
                    "DOCUMENT_NOT_FOUND",
                    "Referenced receipt PDF document was not found for this tenant.",
                    httpStatusCode: 404);
            }

            receiptDocumentId = existingDocId;
        }
        else if (command.ReceiptPdfBytes is { Length: > 0 } pdfBytes)
        {
            receiptDocumentId = Guid.CreateVersion7();
            var ownerId = tx?.Id ?? order.Id;
            await using var pdfStream = new MemoryStream(pdfBytes);

            var stored = await fileStorageService.UploadAsync(
                command.TenantId,
                "PTO_TRANSACTION",
                receiptDocumentId,
                pdfStream,
                "application/pdf",
                ct);

            var fileName = string.IsNullOrWhiteSpace(command.ReceiptFileName)
                ? $"receipt-{order.JurisdictionCode.ToLowerInvariant()}-{order.WindowLabel.ToLowerInvariant()}.pdf"
                : command.ReceiptFileName;

            await documentRecorder.RecordAsync(new DocumentMetadataRecord(
                receiptDocumentId,
                command.TenantId,
                "PTO_TRANSACTION",
                ownerId,
                fileName,
                "application/pdf",
                stored.FileSizeBytes,
                stored.BlobUri,
                stored.Sha256Hash,
                command.ActorId,
                nowUtc), ct);
        }
        else
        {
            throw new DomainException(
                "MISSING_RECEIPT_DOCUMENT",
                "Receipt PDF bytes or an existing receipt document ID is required to reconcile payment.");
        }

        // Golden Rule #2: ONLY ReconcileReceiptCommand transitions order to CONFIRMED_PAID.
        tx?.MarkConfirmed(
            command.ExternalReceiptReference,
            receiptDocumentId,
            command.ActualPtoFee,
            command.ActualAgentFee,
            nowUtc);

        order.ConfirmPaid(
            receiptDocumentId,
            command.ExternalReceiptReference,
            command.ActualPtoFee,
            command.ActualAgentFee,
            nowUtc);

        // Golden Rule #5: Issue separated RENEWAL invoice with explicit pass-through vs service fee line items.
        var existingInvoice = await invoiceRepository.GetByOrderIdAsync(order.Id, command.TenantId, ct);
        RenewalInvoice invoice;
        if (existingInvoice is null)
        {
            invoice = RenewalInvoice.IssueForConfirmedOrder(order, nowUtc);
            await invoiceRepository.AddAsync(invoice, ct);
        }
        else
        {
            invoice = existingInvoice;
        }

        // Enqueue RenewalConfirmedIntegrationEvent via Outbox so Docketing rolls over next window.
        await unitOfWork.EnqueueAsync(new RenewalConfirmedIntegrationEvent(
            Guid.CreateVersion7(),
            command.TenantId,
            order.Id,
            order.DocketEventId,
            order.AssetId,
            order.WindowLabel,
            order.DueDate,
            receiptDocumentId,
            invoice.Id,
            nowUtc), ct);

        await unitOfWork.SaveChangesAsync(ct);

        var txs = await transactionRepository.ListByOrderIdsAsync(command.TenantId, [order.Id], ct);
        return order.ToDto(txs.Select(t => t.ToDto()).ToList());
    }
}
