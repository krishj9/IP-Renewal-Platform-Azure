using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Commands.ReconcileReceipt;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.DispatchBulkBatch;

public sealed record DispatchBulkBatchCommand : IRequest<BulkDispatchResultDto>;

public sealed class DispatchBulkBatchCommandHandler(
    IRequestContext requestContext,
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository,
    IPtoGatewayResolver gatewayResolver,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork,
    ISender sender)
    : IRequestHandler<DispatchBulkBatchCommand, BulkDispatchResultDto>
{
    public async Task<BulkDispatchResultDto> Handle(DispatchBulkBatchCommand command, CancellationToken ct)
    {
        if (requestContext.TenantId is not { } tenantId || tenantId == Guid.Empty)
        {
            throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", httpStatusCode: 403);
        }

        if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Dispatching bulk CSV PTO batches requires PLATFORM_OPS, FINANCE_APPROVER, or SYSTEM role.",
                httpStatusCode: 403);
        }

        var approvedOrders = await orderRepository.ListApprovedByChannelAsync(tenantId, PtoChannel.BULK_CSV, ct);
        if (approvedOrders.Count == 0)
        {
            return new BulkDispatchResultDto(null, 0, 0, 0, []);
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var batchId = $"BATCH-{nowUtc:yyyyMMddHHmmss}-{Guid.CreateVersion7().ToString("N")[..6].ToUpperInvariant()}";

        var txByOrderId = new Dictionary<Guid, PtoTransaction>();
        var paymentRequests = new List<PtoPaymentRequest>(approvedOrders.Count);

        foreach (var order in approvedOrders)
        {
            var idempotencyKey = order.MarkDispatched(nowUtc);
            var tx = PtoTransaction.CreateSubmitted(
                tenantId,
                order.Id,
                PtoChannel.BULK_CSV,
                idempotencyKey,
                order.AttemptCount,
                batchId,
                order.QuotedPtoFee.Currency,
                nowUtc);

            await transactionRepository.AddAsync(tx, ct);
            txByOrderId[order.Id] = tx;

            paymentRequests.Add(new PtoPaymentRequest(
                order.TenantId,
                order.Id,
                order.AssetId,
                order.JurisdictionCode,
                order.WindowLabel,
                idempotencyKey.Value,
                order.QuotedPtoFee,
                order.QuotedAgentFee));
        }

        await unitOfWork.SaveChangesAsync(ct);

        var bulkGateway = gatewayResolver.ResolveBulk();
        var results = await bulkGateway.SubmitBatchAsync(paymentRequests, ct);

        var finalDtos = new List<RenewalOrderDto>(approvedOrders.Count);
        var confirmedCount = 0;
        var exceptionCount = 0;

        foreach (var result in results)
        {
            var order = approvedOrders.First(o => o.Id == result.RenewalOrderId);
            var tx = txByOrderId[order.Id];

            if (result.Outcome == PtoSubmissionOutcome.ConfirmedWithReceipt)
            {
                tx.MarkAwaitingConfirmation(result.ExternalReference, $"Batch {result.BatchId ?? batchId} receipt received.");
                order.MarkAwaitingConfirmation("Batch receipt received; reconciling.", DateTimeOffset.UtcNow);
                await unitOfWork.SaveChangesAsync(ct);

                var confirmedDto = await sender.Send(new ReconcileReceiptCommand(
                    tenantId,
                    order.Id,
                    tx.Id,
                    result.ExternalReference ?? $"BULK-{tx.IdempotencyKey.Value}",
                    result.ActualPtoFee ?? order.QuotedPtoFee,
                    result.ActualAgentFee ?? order.QuotedAgentFee,
                    result.ReceiptPdfBytes,
                    result.ReceiptFileName,
                    ExistingReceiptDocumentId: null,
                    AllowFeeVariance: false,
                    ActorId: "system-bulk-reconciler"), ct);

                confirmedCount++;
                finalDtos.Add(confirmedDto);
            }
            else
            {
                var category = result.Outcome == PtoSubmissionOutcome.InsufficientFunds
                    ? "INSUFFICIENT_FUNDS"
                    : "PARTIAL_BATCH_FAILURE";
                var detail = result.FailureDetail ?? "Bulk CSV batch item failed at PTO.";
                var failNow = DateTimeOffset.UtcNow;

                tx.MarkFailed(result.FailureCode ?? category, detail);
                order.MarkException(detail, null, null, failNow);

                await unitOfWork.EnqueueAsync(new PaymentExceptionRaisedIntegrationEvent(
                    Guid.CreateVersion7(),
                    tenantId,
                    order.Id,
                    tx.Id,
                    PtoChannel.BULK_CSV.ToString(),
                    category,
                    order.DueDate,
                    $"{category} in {result.BatchId ?? batchId} ({order.WindowLabel})",
                    detail,
                    failNow), ct);

                await unitOfWork.SaveChangesAsync(ct);

                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    tenantId,
                    order.Id,
                    tx.Id,
                    PtoChannel.BULK_CSV.ToString(),
                    category,
                    order.DueDate,
                    $"{category} in {result.BatchId ?? batchId} ({order.WindowLabel})",
                    detail), ct);

                exceptionCount++;
                var txs = await transactionRepository.ListByOrderIdsAsync(tenantId, [order.Id], ct);
                finalDtos.Add(order.ToDto(txs.Select(t => t.ToDto()).ToList()));
            }
        }

        return new BulkDispatchResultDto(
            results.FirstOrDefault()?.BatchId ?? batchId,
            approvedOrders.Count,
            confirmedCount,
            exceptionCount,
            finalDtos);
    }
}
