using MockBank.Domain.Entities;

namespace MockBank.Application.Dtos;

// --- Card & Token API DTOs ---

public sealed record CreateTokenRequest(
    string InstrumentType, // CARD | BANK_ACH
    string? CardNumber,    // Ephemeral only — never logged or persisted!
    string? BrandOrBank,
    string? Last4,
    string? RoutingNumber9Digits,
    int? ExpMonth,
    int? ExpYear,
    bool InstantVerified = true);

public sealed record VaultTokenDto(
    Guid Id,
    string Token,
    string InstrumentType,
    string BrandOrBank,
    string Last4,
    string? RoutingLast4,
    int? ExpMonth,
    int? ExpYear,
    string VerificationStatus,
    DateTimeOffset CreatedAtUtc);

public sealed record CreateChargeRequest(
    Guid TenantId,
    Guid? PaymentInstructionId,
    string Token,
    long AmountMinorUnits,
    string Currency,
    bool AutoCapture = false,
    string? StatementDescriptor = null,
    string? RemittanceReference = null);

public sealed record CaptureChargeRequest(long? AmountMinorUnits = null);

public sealed record RefundChargeRequest(long AmountMinorUnits, string? Reason = null);

public sealed record GatewayChargeDto(
    Guid Id,
    string ExternalChargeId,
    string IdempotencyKey,
    Guid TenantId,
    string Token,
    long AuthorizedAmountMinorUnits,
    long CapturedAmountMinorUnits,
    long RefundedAmountMinorUnits,
    long ProcessorFeeMinorUnits,
    string Currency,
    string Status,
    string? NetworkAuthCode,
    string? DeclineCode,
    string? DeclineDetail,
    string BehaviorApplied,
    DateTimeOffset? AuthExpiresAtUtc,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

// --- ACH API DTOs ---

public sealed record VerifyBankAccountRequest(
    string? Token,
    string? BankName,
    string? Last4,
    string? RoutingNumber9Digits,
    bool InstantVerified = false,
    int? MicroDepositAmountA = null,
    int? MicroDepositAmountB = null);

public sealed record VerifyBankAccountResponse(
    string Token,
    bool Verified,
    string VerificationStatus,
    int FailedVerifyAttempts,
    string? Hint);

public sealed record SubmitAchTransferRequest(
    Guid TenantId,
    Guid? PaymentInstructionId,
    string BankAccountToken,
    string Direction, // DEBIT | CREDIT | INBOUND_COLLECTION | OUTBOUND_DISBURSEMENT
    string SecCode,   // CCD | CTX
    long AmountMinorUnits,
    string Currency,
    string? RemittanceReference = null,
    int? SettlementDelaySeconds = null);

public sealed record AchTransferDto(
    Guid Id,
    string ExternalTransferId,
    string IdempotencyKey,
    Guid TenantId,
    string BankAccountToken,
    string Direction,
    string SecCode,
    long AmountMinorUnits,
    string Currency,
    string TraceNumber,
    string Status,
    string? ReturnCode,
    string? ReturnDetail,
    string BehaviorApplied,
    DateTimeOffset EffectiveSettlementAtUtc,
    DateTimeOffset CreatedAtUtc);

// --- Admin QA Control API DTOs ---

public sealed record SetSimulationModeRequest(
    string? Scope, // DEFAULT | CARD | ACH | SFTP_NACHA | SFTP_VCARD | BAI2
    string Mode,   // SUCCESS | TIMEOUT | CARD_DECLINED | ACH_R01_NSF | PARTIAL_BATCH_FAIL | FEE_VARIANCE
    long FeeVarianceMinorUnits = 1_000L,
    int TimeoutDelayMs = 0);

public sealed record SimulationModeDto(
    string ScopeKey,
    string Mode,
    long FeeVarianceMinorUnits,
    int TimeoutDelayMs,
    DateTimeOffset UpdatedAtUtc);

public sealed record TriggerSettlementRequest(
    string? ExternalTransferId = null,
    string? ForceReturnCode = null, // null = honor mode/SUCCESS; or R01 | R02 | R29
    bool DeliverWebhooksImmediately = true);

public sealed record TriggerSettlementResult(
    int SettledCount,
    int ReturnedCount,
    int WebhooksDispatched,
    IReadOnlyList<AchTransferDto> Transfers);

public sealed record TriggerPositivePayExceptionRequest(
    string SerialOrCompanyId,
    string InstrumentKind = "CHECK",
    string? PresentedPayeeName = null,
    long? PresentedAmountMinorUnits = null,
    string Currency = "USD",
    string MismatchReason = "PAYEE_AND_AMOUNT_MISMATCH",
    int CutoffMinutesFromNow = 180,
    string? BankItemReference = null);

public sealed record PositivePaySimulatedExceptionDto(
    Guid Id,
    string BankItemReference,
    string InstrumentKind,
    string PresentedSerialOrCompanyId,
    string PresentedPayeeName,
    long PresentedAmountMinorUnits,
    string Currency,
    string MismatchReason,
    DateTimeOffset CutoffAtUtc,
    string Status,
    string UploadedSftpFileName);

public sealed record GenerateBai2Request(
    DateOnly? AsOfDate = null,
    long? UnmatchedBankFeeMinorUnits = null,
    string? FeeVarianceCustomerRef = null,
    long? FeeVarianceDeltaMinorUnits = null,
    bool DropToSftp = true);

public sealed record GenerateBai2Result(
    Guid StatementId,
    string FileId,
    string FileName,
    DateOnly AsOfDate,
    long OpeningLedgerMinorUnits,
    long ClosingLedgerMinorUnits,
    long TotalCreditsMinorUnits,
    long TotalDebitsMinorUnits,
    long FileControlTotalMinorUnits,
    int TransactionCount,
    int PhysicalRecordCount,
    string FileSha256,
    bool DroppedToSftp,
    string RawBai2Content);

public sealed record SftpPollSummary(
    int NachaBatchesProcessed,
    int VirtualCardBatchesProcessed,
    int PositivePayIssueFilesProcessed,
    int PositivePayDecisionFilesProcessed,
    IReadOnlyList<string> Notes);

public static class MockBankDtoMapper
{
    public static VaultTokenDto ToDto(this VaultToken t) =>
        new(t.Id, t.Token, t.InstrumentType, t.BrandOrBank, t.Last4, t.RoutingLast4,
            t.ExpMonth, t.ExpYear, t.VerificationStatus, t.CreatedAtUtc);

    public static GatewayChargeDto ToDto(this GatewayCharge c) =>
        new(c.Id, c.ExternalChargeId, c.IdempotencyKey, c.TenantId, c.Token,
            c.AuthorizedAmountMinorUnits, c.CapturedAmountMinorUnits, c.RefundedAmountMinorUnits,
            c.ProcessorFeeMinorUnits, c.Currency, c.Status, c.NetworkAuthCode,
            c.DeclineCode, c.DeclineDetail, c.BehaviorApplied, c.AuthExpiresAtUtc,
            c.CreatedAtUtc, c.UpdatedAtUtc);

    public static AchTransferDto ToDto(this AchTransfer a) =>
        new(a.Id, a.ExternalTransferId, a.IdempotencyKey, a.TenantId, a.BankAccountToken,
            a.Direction, a.SecCode, a.AmountMinorUnits, a.Currency, a.TraceNumber,
            a.Status, a.ReturnCode, a.ReturnDetail, a.BehaviorApplied,
            a.EffectiveSettlementAtUtc, a.CreatedAtUtc);

    public static SimulationModeDto ToDto(this SimulationSetting s) =>
        new(s.ScopeKey, s.Mode, s.FeeVarianceMinorUnits, s.TimeoutDelayMs, s.UpdatedAtUtc);
}
