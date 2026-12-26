using System.Collections.Concurrent;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;

public sealed class MockApiPtoAdapter(IMockPtoModeStore modeStore) : IPtoPaymentGateway
{
    private readonly ConcurrentDictionary<string, PtoSubmissionResult> _ledger = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, PtoReceiptResult> _receipts = new(StringComparer.Ordinal);

    public PtoChannel Channel => PtoChannel.API_REST;

    public Task<PtoSubmissionResult> SubmitPaymentAsync(PtoPaymentRequest request, CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(request.IdempotencyKey, out var prior))
        {
            return Task.FromResult(prior);
        }

        var mode = modeStore.GetMode(Channel);

        if (mode == MockPtoMode.TIMEOUT)
        {
            // Simulate a network timeout AFTER request leaves our host; status is ambiguous.
            var ambiguous = new PtoSubmissionResult(
                request.RenewalOrderId,
                request.IdempotencyKey,
                PtoSubmissionOutcome.TimedOut,
                null,
                null,
                null,
                null,
                null,
                null,
                "PAYMENT_TIMEOUT",
                "Mock-API-PTO timed out after submission; status unknown — do not auto-retry.");

            _ledger[request.IdempotencyKey] = ambiguous;
            throw new TimeoutException(ambiguous.FailureDetail);
        }

        if (mode == MockPtoMode.HTTP_500)
        {
            var err = new PtoSubmissionResult(
                request.RenewalOrderId,
                request.IdempotencyKey,
                PtoSubmissionOutcome.Rejected,
                null,
                null,
                null,
                null,
                null,
                null,
                "HTTP_ERROR",
                "Mock-API-PTO returned HTTP 500 Internal Server Error.");

            _ledger[request.IdempotencyKey] = err;
            return Task.FromResult(err);
        }

        var externalRef = $"API-RCPT-{Guid.CreateVersion7().ToString("N")[..10].ToUpperInvariant()}";
        var fileName = $"api-receipt-{request.JurisdictionCode.ToLowerInvariant()}-{request.WindowLabel.ToLowerInvariant()}.pdf";
        var pdfBytes = MockReceiptPdfGenerator.Generate(
            "API_REST",
            externalRef,
            request.RenewalOrderId,
            request.JurisdictionCode,
            request.WindowLabel,
            request.QuotedPtoFee.AmountMinorUnits,
            request.QuotedAgentFee.AmountMinorUnits,
            request.QuotedPtoFee.Currency);

        _receipts[externalRef] = new PtoReceiptResult(externalRef, fileName, pdfBytes);

        var success = new PtoSubmissionResult(
            request.RenewalOrderId,
            request.IdempotencyKey,
            PtoSubmissionOutcome.ConfirmedWithReceipt,
            null,
            externalRef,
            request.QuotedPtoFee,
            request.QuotedAgentFee,
            pdfBytes,
            fileName,
            null,
            null);

        _ledger[request.IdempotencyKey] = success;
        return Task.FromResult(success);
    }

    public Task<PtoStatusCheckResult> CheckStatusAsync(string idempotencyKey, CancellationToken ct = default)
    {
        if (_ledger.TryGetValue(idempotencyKey, out var prior) &&
            prior.Outcome == PtoSubmissionOutcome.ConfirmedWithReceipt)
        {
            return Task.FromResult(new PtoStatusCheckResult(
                idempotencyKey,
                IsConfirmed: true,
                prior.ExternalReference,
                prior.ActualPtoFee,
                prior.ActualAgentFee,
                prior.ReceiptPdfBytes,
                prior.ReceiptFileName,
                "Confirmed settled by Mock-API-PTO ledger."));
        }

        return Task.FromResult(new PtoStatusCheckResult(
            idempotencyKey,
            IsConfirmed: false,
            null,
            null,
            null,
            null,
            null,
            "Status still ambiguous after timeout — requires Platform Ops verification."));
    }

    public Task<PtoReceiptResult?> FetchReceiptAsync(string externalRef, CancellationToken ct = default)
    {
        _receipts.TryGetValue(externalRef, out var receipt);
        return Task.FromResult(receipt);
    }
}
