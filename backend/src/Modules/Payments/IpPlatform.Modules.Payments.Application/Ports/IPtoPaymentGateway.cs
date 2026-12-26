using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Application.Ports;

public sealed record PtoPaymentRequest(
    Guid TenantId,
    Guid RenewalOrderId,
    Guid AssetId,
    string JurisdictionCode,
    string WindowLabel,
    string IdempotencyKey,
    Money QuotedPtoFee,
    Money QuotedAgentFee);

public enum PtoSubmissionOutcome
{
    ConfirmedWithReceipt,
    AwaitingConfirmation,
    TimedOut,
    FeeVariance,
    InsufficientFunds,
    Rejected
}

public sealed record PtoSubmissionResult(
    Guid RenewalOrderId,
    string IdempotencyKey,
    PtoSubmissionOutcome Outcome,
    string? BatchId,
    string? ExternalReference,
    Money? ActualPtoFee,
    Money? ActualAgentFee,
    byte[]? ReceiptPdfBytes,
    string? ReceiptFileName,
    string? FailureCode,
    string? FailureDetail);

public sealed record PtoStatusCheckResult(
    string IdempotencyKey,
    bool IsConfirmed,
    string? ExternalReference,
    Money? ActualPtoFee,
    Money? ActualAgentFee,
    byte[]? ReceiptPdfBytes,
    string? ReceiptFileName,
    string StatusDetail);

public sealed record PtoReceiptResult(
    string ExternalReference,
    string FileName,
    byte[] PdfBytes);

public interface IPtoPaymentGateway
{
    PtoChannel Channel { get; }
    Task<PtoSubmissionResult> SubmitPaymentAsync(PtoPaymentRequest request, CancellationToken ct = default);
    Task<PtoStatusCheckResult> CheckStatusAsync(string idempotencyKey, CancellationToken ct = default);
    Task<PtoReceiptResult?> FetchReceiptAsync(string externalRef, CancellationToken ct = default);
}

public interface IBulkPtoBatchGateway : IPtoPaymentGateway
{
    Task<IReadOnlyList<PtoSubmissionResult>> SubmitBatchAsync(
        IReadOnlyList<PtoPaymentRequest> requests,
        CancellationToken ct = default);
}

public interface IPtoGatewayResolver
{
    IPtoPaymentGateway Resolve(PtoChannel channel);
    IBulkPtoBatchGateway ResolveBulk();
}

public interface IMockPtoModeStore
{
    MockPtoMode GetMode(PtoChannel channel);
    void SetMode(PtoChannel channel, MockPtoMode mode);
    IReadOnlyDictionary<PtoChannel, MockPtoMode> GetAllModes();
}
