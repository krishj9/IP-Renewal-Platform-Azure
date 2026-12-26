using System.Collections.Concurrent;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;

public sealed class MockAgentPtoAdapter(IMockPtoModeStore modeStore) : IPtoPaymentGateway
{
    public const long SimulatedFxVarianceMinorUnits = 12_000L; // +$120.00 FX discrepancy (> $25 tolerance)
    private readonly ConcurrentDictionary<string, PtoReceiptResult> _receipts = new(StringComparer.Ordinal);

    public PtoChannel Channel => PtoChannel.LOCAL_AGENT;

    public Task<PtoSubmissionResult> SubmitPaymentAsync(PtoPaymentRequest request, CancellationToken ct = default)
    {
        var mode = modeStore.GetMode(Channel);
        var externalRef = $"AGENT-{request.JurisdictionCode}-{Guid.CreateVersion7().ToString("N")[..8].ToUpperInvariant()}";

        if (mode == MockPtoMode.FEE_VARIANCE)
        {
            var actualPtoFee = Money.FromMinorUnits(
                request.QuotedPtoFee.AmountMinorUnits + SimulatedFxVarianceMinorUnits,
                request.QuotedPtoFee.Currency);

            return Task.FromResult(new PtoSubmissionResult(
                request.RenewalOrderId,
                request.IdempotencyKey,
                PtoSubmissionOutcome.FeeVariance,
                null,
                externalRef,
                actualPtoFee,
                request.QuotedAgentFee,
                null,
                null,
                "FEE_VARIANCE",
                $"Foreign agent reported FX fee increase of +{SimulatedFxVarianceMinorUnits} {request.QuotedPtoFee.Currency} minor units (exceeds tolerance)."));
        }

        var fileName = $"agent-receipt-{request.JurisdictionCode.ToLowerInvariant()}-{request.WindowLabel.ToLowerInvariant()}.pdf";
        var pdfBytes = MockReceiptPdfGenerator.Generate(
            "LOCAL_AGENT",
            externalRef,
            request.RenewalOrderId,
            request.JurisdictionCode,
            request.WindowLabel,
            request.QuotedPtoFee.AmountMinorUnits,
            request.QuotedAgentFee.AmountMinorUnits,
            request.QuotedPtoFee.Currency);

        _receipts[externalRef] = new PtoReceiptResult(externalRef, fileName, pdfBytes);

        return Task.FromResult(new PtoSubmissionResult(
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
            null));
    }

    public Task<PtoStatusCheckResult> CheckStatusAsync(string idempotencyKey, CancellationToken ct = default)
    {
        return Task.FromResult(new PtoStatusCheckResult(
            idempotencyKey,
            IsConfirmed: false,
            null,
            null,
            null,
            null,
            null,
            "Awaiting foreign local agent receipt submission."));
    }

    public Task<PtoReceiptResult?> FetchReceiptAsync(string externalRef, CancellationToken ct = default)
    {
        _receipts.TryGetValue(externalRef, out var receipt);
        return Task.FromResult(receipt);
    }
}
