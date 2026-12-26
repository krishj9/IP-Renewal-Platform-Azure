using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.IntegrationEvents;
using IpPlatform.Modules.Payments.Application.Commands.ReconcileReceipt;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.DispatchRenewal;

public sealed record DispatchRenewalCommand(
    Guid TenantId,
    Guid RenewalOrderId,
    bool AllowBulkSingleDispatch = false) : IRequest<RenewalOrderDto?>;

public sealed class DispatchRenewalCommandHandler(
    IRenewalOrderRepository orderRepository,
    IPtoTransactionRepository transactionRepository,
    IPtoGatewayResolver gatewayResolver,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork,
    ISender sender)
    : IRequestHandler<DispatchRenewalCommand, RenewalOrderDto?>
{
    public async Task<RenewalOrderDto?> Handle(DispatchRenewalCommand command, CancellationToken ct)
    {
        var order = await orderRepository.GetByIdAsync(command.RenewalOrderId, command.TenantId, ct);
        if (order is null || order.Status != RenewalOrderStatus.APPROVED)
        {
            return null;
        }

        // BULK_CSV orders remain APPROVED in the queue until the scheduled/explicit batch flush
        // (POST /api/v1/renewals/bulk/dispatch) bundles them into one SFTP CSV file.
        if (order.Channel == PtoChannel.BULK_CSV && !command.AllowBulkSingleDispatch)
        {
            var existingTxs = await transactionRepository.ListByOrderIdsAsync(command.TenantId, [order.Id], ct);
            return order.ToDto(existingTxs.Select(t => t.ToDto()).ToList());
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var idempotencyKey = order.MarkDispatched(nowUtc);

        var tx = PtoTransaction.CreateSubmitted(
            command.TenantId,
            order.Id,
            order.Channel,
            idempotencyKey,
            order.AttemptCount,
            batchId: null,
            order.QuotedPtoFee.Currency,
            nowUtc);

        await transactionRepository.AddAsync(tx, ct);
        await unitOfWork.SaveChangesAsync(ct);

        var gateway = gatewayResolver.Resolve(order.Channel);
        var paymentRequest = new PtoPaymentRequest(
            order.TenantId,
            order.Id,
            order.AssetId,
            order.JurisdictionCode,
            order.WindowLabel,
            idempotencyKey.Value,
            order.QuotedPtoFee,
            order.QuotedAgentFee);

        PtoSubmissionResult submission;
        try
        {
            submission = await gateway.SubmitPaymentAsync(paymentRequest, ct);
        }
        catch (TimeoutException ex)
        {
            submission = new PtoSubmissionResult(
                order.Id,
                idempotencyKey.Value,
                PtoSubmissionOutcome.TimedOut,
                null,
                null,
                null,
                null,
                null,
                null,
                "PAYMENT_TIMEOUT",
                ex.Message);
        }
        catch (HttpRequestException ex)
        {
            submission = new PtoSubmissionResult(
                order.Id,
                idempotencyKey.Value,
                PtoSubmissionOutcome.TimedOut,
                null,
                null,
                null,
                null,
                null,
                null,
                "PAYMENT_TIMEOUT",
                ex.Message);
        }

        return await ProcessSubmissionOutcomeAsync(order, tx, submission, ct);
    }

    private async Task<RenewalOrderDto> ProcessSubmissionOutcomeAsync(
        RenewalOrder order,
        PtoTransaction tx,
        PtoSubmissionResult submission,
        CancellationToken ct)
    {
        var nowUtc = DateTimeOffset.UtcNow;

        switch (submission.Outcome)
        {
            case PtoSubmissionOutcome.ConfirmedWithReceipt:
                // Golden Rule #2: Mark AWAITING_CONFIRMATION first; only ReconcileReceiptCommand sets CONFIRMED_PAID.
                tx.MarkAwaitingConfirmation(submission.ExternalReference, "Receipt received; reconciling.");
                order.MarkAwaitingConfirmation("Receipt received; pending reconciliation.", nowUtc);
                await unitOfWork.SaveChangesAsync(ct);

                return await sender.Send(new ReconcileReceiptCommand(
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    submission.ExternalReference ?? $"EXT-{tx.IdempotencyKey.Value}",
                    submission.ActualPtoFee ?? order.QuotedPtoFee,
                    submission.ActualAgentFee ?? order.QuotedAgentFee,
                    submission.ReceiptPdfBytes,
                    submission.ReceiptFileName,
                    ExistingReceiptDocumentId: null,
                    AllowFeeVariance: false,
                    ActorId: "system-reconciler"), ct);

            case PtoSubmissionOutcome.TimedOut:
                // Golden Rule #3: NEVER auto-retry timeouts. Hold in AWAITING_CONFIRMATION,
                // schedule read-only CheckPtoStatus, and alert Platform Ops.
                var timeoutDetail = submission.FailureDetail ?? "PTO gateway timed out after submission; status unknown.";
                tx.MarkTimedOut(timeoutDetail);
                order.MarkAwaitingConfirmation(timeoutDetail, nowUtc);

                await unitOfWork.EnqueueAsync(new CheckPtoStatusIntegrationEvent(
                    Guid.CreateVersion7(),
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    tx.IdempotencyKey.Value,
                    nowUtc), ct);

                await unitOfWork.EnqueueAsync(new PaymentExceptionRaisedIntegrationEvent(
                    Guid.CreateVersion7(),
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    "PAYMENT_TIMEOUT",
                    order.DueDate,
                    $"Timeout on {order.Channel} for {order.JurisdictionCode} {order.WindowLabel}",
                    timeoutDetail,
                    nowUtc), ct);

                await unitOfWork.SaveChangesAsync(ct);

                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    "PAYMENT_TIMEOUT",
                    order.DueDate,
                    $"Timeout on {order.Channel} for {order.JurisdictionCode} {order.WindowLabel}",
                    timeoutDetail), ct);
                break;

            case PtoSubmissionOutcome.FeeVariance:
                var varianceDetail = submission.FailureDetail ?? "Foreign agent reported fee variance exceeding tolerance.";
                var actualPto = submission.ActualPtoFee ?? order.QuotedPtoFee;
                var actualAgent = submission.ActualAgentFee ?? order.QuotedAgentFee;
                tx.MarkFeeVariance(submission.ExternalReference, actualPto, actualAgent, varianceDetail);
                order.MarkException(varianceDetail, actualPto, actualAgent, nowUtc);

                await unitOfWork.EnqueueAsync(new PaymentExceptionRaisedIntegrationEvent(
                    Guid.CreateVersion7(),
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    "FEE_VARIANCE",
                    order.DueDate,
                    $"Fee variance on {order.JurisdictionCode} {order.WindowLabel}",
                    varianceDetail,
                    nowUtc), ct);

                await unitOfWork.SaveChangesAsync(ct);

                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    "FEE_VARIANCE",
                    order.DueDate,
                    $"Fee variance on {order.JurisdictionCode} {order.WindowLabel}",
                    varianceDetail), ct);
                break;

            case PtoSubmissionOutcome.AwaitingConfirmation:
                tx.MarkAwaitingConfirmation(submission.ExternalReference, submission.FailureDetail);
                order.MarkAwaitingConfirmation(submission.FailureDetail ?? "Awaiting external PTO confirmation.", nowUtc);
                await unitOfWork.SaveChangesAsync(ct);
                break;

            case PtoSubmissionOutcome.InsufficientFunds:
            case PtoSubmissionOutcome.Rejected:
            default:
                var failureCode = submission.FailureCode ?? (submission.Outcome == PtoSubmissionOutcome.InsufficientFunds
                    ? "INSUFFICIENT_FUNDS"
                    : "HTTP_ERROR");
                var failureDetail = submission.FailureDetail ?? "PTO gateway rejected payment.";
                tx.MarkFailed(failureCode, failureDetail);
                order.MarkException(failureDetail, null, null, nowUtc);

                await unitOfWork.EnqueueAsync(new PaymentExceptionRaisedIntegrationEvent(
                    Guid.CreateVersion7(),
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    failureCode,
                    order.DueDate,
                    $"{failureCode} on {order.Channel} ({order.JurisdictionCode} {order.WindowLabel})",
                    failureDetail,
                    nowUtc), ct);

                await unitOfWork.SaveChangesAsync(ct);

                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    order.TenantId,
                    order.Id,
                    tx.Id,
                    order.Channel.ToString(),
                    failureCode,
                    order.DueDate,
                    $"{failureCode} on {order.Channel} ({order.JurisdictionCode} {order.WindowLabel})",
                    failureDetail), ct);
                break;
        }

        var txs = await transactionRepository.ListByOrderIdsAsync(order.TenantId, [order.Id], ct);
        return order.ToDto(txs.Select(t => t.ToDto()).ToList());
    }
}
