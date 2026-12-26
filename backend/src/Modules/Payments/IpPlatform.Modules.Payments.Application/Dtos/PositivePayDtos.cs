using IpPlatform.Modules.Payments.Domain.Aggregates;

namespace IpPlatform.Modules.Payments.Application.Dtos;

public sealed record PositivePayIssueDto(
    Guid Id,
    Guid TenantId,
    Guid? RenewalOrderId,
    string InstrumentKind,
    string BankAccountMasked,
    string SerialOrCompanyId,
    string PayeeOrOriginatorName,
    long AuthorizedAmountMinorUnits,
    string Currency,
    string Status,
    string? TransmittedBatchFile,
    string CreatedByActorId,
    DateTimeOffset IssuedAtUtc);

public sealed record PositivePayExceptionDto(
    Guid Id,
    Guid TenantId,
    Guid? PositivePayIssueId,
    Guid? ExceptionTicketId,
    string BankItemReference,
    string InstrumentKind,
    string PresentedSerialOrCompanyId,
    string PresentedPayeeName,
    long PresentedAmountMinorUnits,
    string Currency,
    string? IssuedPayeeName,
    long? IssuedAmountMinorUnits,
    string MismatchReason,
    DateTimeOffset CutoffAtUtc,
    string Status,
    string? Decision,
    string? DecidedByActorId,
    string? DecisionNotes,
    DateTimeOffset? DecidedAtUtc,
    DateTimeOffset CreatedAtUtc);

public sealed record PositivePayTransmitResultDto(
    string BatchFileName,
    string CiphertextSha256,
    int RecordCount,
    long TotalAuthorizedMinorUnits,
    string Currency,
    IReadOnlyList<PositivePayIssueDto> Issues);

public sealed record PositivePayCutoffEnforcementResultDto(
    int AutoReturnedCount,
    string? DecisionBatchFile,
    IReadOnlyList<PositivePayExceptionDto> AutoReturnedItems);

public static class PositivePayMappings
{
    public static PositivePayIssueDto ToDto(this PositivePayIssueRecord rec) => new(
        rec.Id,
        rec.TenantId,
        rec.RenewalOrderId,
        rec.InstrumentKind.ToString(),
        rec.BankAccountMasked,
        rec.SerialOrCompanyId,
        rec.PayeeOrOriginatorName,
        rec.AuthorizedAmount.AmountMinorUnits,
        rec.AuthorizedAmount.Currency,
        rec.Status.ToString(),
        rec.TransmittedBatchFile,
        rec.CreatedByActorId,
        rec.IssuedAtUtc);

    public static PositivePayExceptionDto ToDto(this PositivePayException ex) => new(
        ex.Id,
        ex.TenantId,
        ex.PositivePayIssueId,
        ex.ExceptionTicketId,
        ex.BankItemReference,
        ex.InstrumentKind.ToString(),
        ex.PresentedSerialOrCompanyId,
        ex.PresentedPayeeName,
        ex.PresentedAmount.AmountMinorUnits,
        ex.PresentedAmount.Currency,
        ex.IssuedPayeeName,
        ex.IssuedAmountMinorUnits,
        ex.MismatchReason,
        ex.CutoffAtUtc,
        ex.Status.ToString(),
        ex.Decision?.ToString(),
        ex.DecidedByActorId,
        ex.DecisionNotes,
        ex.DecidedAtUtc,
        ex.CreatedAtUtc);
}
