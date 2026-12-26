using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

public sealed class PositivePayIssueRecord : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid? RenewalOrderId { get; private set; }
    public PositivePayInstrumentKind InstrumentKind { get; private set; }
    public string BankAccountMasked { get; private set; } = string.Empty;
    public string SerialOrCompanyId { get; private set; } = string.Empty;
    public string PayeeOrOriginatorName { get; private set; } = string.Empty;
    public Money AuthorizedAmount { get; private set; } = Money.Zero("USD");
    public PositivePayIssueStatus Status { get; private set; }
    public string? TransmittedBatchFile { get; private set; }
    public string CreatedByActorId { get; private set; } = string.Empty;
    public DateTimeOffset IssuedAtUtc { get; private set; }

    private PositivePayIssueRecord()
    {
    }

    private PositivePayIssueRecord(
        Guid id,
        Guid tenantId,
        Guid? renewalOrderId,
        PositivePayInstrumentKind instrumentKind,
        string bankAccountMasked,
        string serialOrCompanyId,
        string payeeOrOriginatorName,
        Money authorizedAmount,
        string createdByActorId,
        DateTimeOffset issuedAtUtc) : base(id)
    {
        TenantId = tenantId;
        RenewalOrderId = renewalOrderId;
        InstrumentKind = instrumentKind;
        BankAccountMasked = bankAccountMasked;
        SerialOrCompanyId = serialOrCompanyId;
        PayeeOrOriginatorName = payeeOrOriginatorName;
        AuthorizedAmount = authorizedAmount;
        Status = PositivePayIssueStatus.STAGED;
        CreatedByActorId = createdByActorId;
        IssuedAtUtc = issuedAtUtc;
    }

    public static PositivePayIssueRecord Stage(
        Guid tenantId,
        Guid? renewalOrderId,
        PositivePayInstrumentKind instrumentKind,
        string bankAccountMasked,
        string serialOrCompanyId,
        string payeeOrOriginatorName,
        Money authorizedAmount,
        string createdByActorId,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.");
        }

        if (string.IsNullOrWhiteSpace(serialOrCompanyId) || string.IsNullOrWhiteSpace(payeeOrOriginatorName))
        {
            throw new DomainException("INVALID_POSITIVE_PAY_ISSUE", "Serial/Company ID and Payee/Originator Name are required.");
        }

        if (authorizedAmount.AmountMinorUnits <= 0)
        {
            throw new DomainException("INVALID_POSITIVE_PAY_AMOUNT", "Authorized amount must be positive.");
        }

        return new PositivePayIssueRecord(
            Guid.CreateVersion7(),
            tenantId,
            renewalOrderId,
            instrumentKind,
            string.IsNullOrWhiteSpace(bankAccountMasked) ? "****7766" : bankAccountMasked.Trim(),
            serialOrCompanyId.Trim().ToUpperInvariant(),
            payeeOrOriginatorName.Trim().ToUpperInvariant(),
            authorizedAmount,
            string.IsNullOrWhiteSpace(createdByActorId) ? "system" : createdByActorId.Trim(),
            nowUtc);
    }

    public void MarkTransmitted(string batchFileName)
    {
        TransmittedBatchFile = batchFileName.Trim();
        Status = PositivePayIssueStatus.TRANSMITTED;
    }
}
