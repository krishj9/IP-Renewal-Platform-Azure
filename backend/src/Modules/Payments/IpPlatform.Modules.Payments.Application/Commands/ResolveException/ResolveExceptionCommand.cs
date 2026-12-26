using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.ReconcileReceipt;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.ResolveException;

public sealed record ResolveExceptionCommand(
    Guid ExceptionTicketId,
    string Action,
    Guid? ReceiptDocumentId,
    string? ExternalReceiptReference,
    long? ActualPtoFeeMinorUnits,
    long? ActualAgentFeeMinorUnits,
    string? Notes) : IRequest<ResolveExceptionResultDto>;

public sealed class ResolveExceptionCommandHandler(
    IRequestContext requestContext,
    IExceptionTicketService exceptionTicketService,
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository,
    IPaymentsUnitOfWork unitOfWork,
    ISender sender)
    : IRequestHandler<ResolveExceptionCommand, ResolveExceptionResultDto>
{
    public async Task<ResolveExceptionResultDto> Handle(ResolveExceptionCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", httpStatusCode: 403);
        }

        if (!string.Equals(requestContext.Role, Roles.PlatformOps, StringComparison.Ordinal))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                $"Resolving exceptions requires role '{Roles.PlatformOps}' (or alias '{Roles.OpsAdmin}').",
                httpStatusCode: 403);
        }

        if (!Enum.TryParse<ExceptionResolutionAction>(command.Action?.Trim(), ignoreCase: true, out var action))
        {
            throw new DomainException(
                "INVALID_RESOLUTION_ACTION",
                "Action must be 'CONTROLLED_RETRY', 'APPROVE_FEE_VARIANCE', or 'MANUAL_RECEIPT'.",
                httpStatusCode: 400);
        }

        var ticket = await exceptionTicketService.GetByIdAsync(command.ExceptionTicketId, tenantId, ct);
        if (ticket is null)
        {
            throw new DomainException("EXCEPTION_TICKET_NOT_FOUND", "Exception ticket was not found for this tenant.", httpStatusCode: 404);
        }

        if (string.Equals(ticket.Status, "RESOLVED", StringComparison.OrdinalIgnoreCase))
        {
            throw new DomainException("EXCEPTION_ALREADY_RESOLVED", "Exception ticket has already been resolved.", httpStatusCode: 409);
        }

        var order = await orderRepository.GetByIdAsync(ticket.RenewalOrderId, tenantId, ct);
        if (order is null)
        {
            throw new DomainException("RENEWAL_ORDER_NOT_FOUND", "Associated renewal order was not found for this tenant.", httpStatusCode: 404);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        RenewalOrderDto updatedOrderDto;

        switch (action)
        {
            case ExceptionResolutionAction.CONTROLLED_RETRY:
                order.PrepareControlledRetry(requestContext.ActorId, nowUtc);
                await unitOfWork.EnqueueAsync(new RenewalApprovedIntegrationEvent(
                    Guid.CreateVersion7(),
                    tenantId,
                    order.Id,
                    order.Channel.ToString(),
                    order.AttemptCount + 1,
                    requestContext.ActorId,
                    nowUtc), ct);
                await unitOfWork.SaveChangesAsync(ct);

                var retryTxs = await transactionRepository.ListByOrderIdsAsync(tenantId, [order.Id], ct);
                updatedOrderDto = order.ToDto(retryTxs.Select(t => t.ToDto()).ToList());
                break;

            case ExceptionResolutionAction.APPROVE_FEE_VARIANCE:
            {
                var actualPto = command.ActualPtoFeeMinorUnits.HasValue
                    ? Money.FromMinorUnits(command.ActualPtoFeeMinorUnits.Value, order.QuotedPtoFee.Currency)
                    : order.ActualPtoFeeOrQuoted;
                var actualAgent = command.ActualAgentFeeMinorUnits.HasValue
                    ? Money.FromMinorUnits(command.ActualAgentFeeMinorUnits.Value, order.QuotedAgentFee.Currency)
                    : order.ActualAgentFeeOrQuoted;

                var externalRef = string.IsNullOrWhiteSpace(command.ExternalReceiptReference)
                    ? $"AGENT-VAR-{order.Id.ToString("N")[..8].ToUpperInvariant()}"
                    : command.ExternalReceiptReference.Trim();

                byte[]? generatedPdf = null;
                if (command.ReceiptDocumentId is null || command.ReceiptDocumentId == Guid.Empty)
                {
                    generatedPdf = BuildMinimalReceiptPdf(order.Id, externalRef, actualPto, actualAgent);
                }

                updatedOrderDto = await sender.Send(new ReconcileReceiptCommand(
                    tenantId,
                    order.Id,
                    ticket.PtoTransactionId,
                    externalRef,
                    actualPto,
                    actualAgent,
                    generatedPdf,
                    $"agent-variance-receipt-{order.WindowLabel.ToLowerInvariant()}.pdf",
                    command.ReceiptDocumentId,
                    AllowFeeVariance: true,
                    ActorId: requestContext.ActorId), ct);
                break;
            }

            case ExceptionResolutionAction.MANUAL_RECEIPT:
            {
                if (command.ReceiptDocumentId is null || command.ReceiptDocumentId == Guid.Empty)
                {
                    throw new DomainException(
                        "MISSING_RECEIPT_DOCUMENT",
                        "Manual receipt resolution requires an uploaded 'receiptDocumentId' (POST /api/v1/documents with ownerType=PTO_TRANSACTION).",
                        httpStatusCode: 400);
                }

                var actualPto = command.ActualPtoFeeMinorUnits.HasValue
                    ? Money.FromMinorUnits(command.ActualPtoFeeMinorUnits.Value, order.QuotedPtoFee.Currency)
                    : order.ActualPtoFeeOrQuoted;
                var actualAgent = command.ActualAgentFeeMinorUnits.HasValue
                    ? Money.FromMinorUnits(command.ActualAgentFeeMinorUnits.Value, order.QuotedAgentFee.Currency)
                    : order.ActualAgentFeeOrQuoted;

                var externalRef = string.IsNullOrWhiteSpace(command.ExternalReceiptReference)
                    ? $"MANUAL-RCPT-{order.Id.ToString("N")[..8].ToUpperInvariant()}"
                    : command.ExternalReceiptReference.Trim();

                updatedOrderDto = await sender.Send(new ReconcileReceiptCommand(
                    tenantId,
                    order.Id,
                    ticket.PtoTransactionId,
                    externalRef,
                    actualPto,
                    actualAgent,
                    ReceiptPdfBytes: null,
                    ReceiptFileName: null,
                    ExistingReceiptDocumentId: command.ReceiptDocumentId,
                    AllowFeeVariance: true,
                    ActorId: requestContext.ActorId), ct);
                break;
            }

            default:
                throw new DomainException("INVALID_RESOLUTION_ACTION", "Unsupported resolution action.", httpStatusCode: 400);
        }

        var resolvedTicket = await exceptionTicketService.ResolveAsync(
            ticket.Id,
            tenantId,
            action.ToString(),
            command.Notes,
            requestContext.ActorId,
            ct);

        return new ResolveExceptionResultDto(resolvedTicket, updatedOrderDto);
    }

    private static byte[] BuildMinimalReceiptPdf(Guid orderId, string externalRef, Money ptoFee, Money agentFee)
    {
        var content = $"%PDF-1.4\n% Official Approved Variance Receipt\n% Order: {orderId}\n% Ref: {externalRef}\n% PTO: {ptoFee}\n% Agent: {agentFee}\n1 0 obj << /Type /Catalog >> endobj\ntrailer << /Root 1 0 R >>\n%%EOF\n";
        return Encoding.ASCII.GetBytes(content);
    }
}
