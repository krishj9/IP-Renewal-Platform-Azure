using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Entities;

public sealed class Bai2TransactionLine : Entity<Guid>
{
    public Guid StatementFileId { get; private set; }
    public Guid TenantId { get; private set; }
    public string AccountNumberMasked { get; private set; } = string.Empty;
    public string TypeCode { get; private set; } = string.Empty;
    public Bai2TransactionDirection Direction { get; private set; }
    public Money Amount { get; private set; } = Money.Zero("USD");
    public string BankReference { get; private set; } = string.Empty;
    public string CustomerReference { get; private set; } = string.Empty;
    public string RemittanceText { get; private set; } = string.Empty;
    public Bai2LineMatchStatus MatchStatus { get; private set; }

    private Bai2TransactionLine()
    {
    }

    private Bai2TransactionLine(
        Guid id,
        Guid statementFileId,
        Guid tenantId,
        string accountNumberMasked,
        string typeCode,
        Bai2TransactionDirection direction,
        Money amount,
        string bankReference,
        string customerReference,
        string remittanceText) : base(id)
    {
        StatementFileId = statementFileId;
        TenantId = tenantId;
        AccountNumberMasked = accountNumberMasked;
        TypeCode = typeCode;
        Direction = direction;
        Amount = amount;
        BankReference = bankReference;
        CustomerReference = customerReference;
        RemittanceText = remittanceText;
        MatchStatus = Bai2LineMatchStatus.UNMATCHED;
    }

    public static Bai2TransactionLine Create(
        Guid statementFileId,
        Guid tenantId,
        string accountNumberMasked,
        string typeCode,
        Bai2TransactionDirection direction,
        Money amount,
        string bankReference,
        string customerReference,
        string remittanceText)
    {
        if (amount.AmountMinorUnits < 0)
        {
            throw new DomainException("INVALID_BAI2_AMOUNT", "BAI2 transaction amount cannot be negative.");
        }

        return new Bai2TransactionLine(
            Guid.CreateVersion7(),
            statementFileId,
            tenantId,
            accountNumberMasked,
            typeCode.Trim(),
            direction,
            amount,
            bankReference.Trim(),
            customerReference.Trim(),
            remittanceText.Trim());
    }

    public void MarkMatchStatus(Bai2LineMatchStatus status) => MatchStatus = status;
}

public sealed class VarianceJournalLine : Entity<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid CashReconciliationMatchId { get; private set; }
    public string Category { get; private set; } = string.Empty;
    public long VarianceMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string Explanation { get; private set; } = string.Empty;
    public DateTimeOffset RecordedAtUtc { get; private set; }

    private VarianceJournalLine()
    {
    }

    public static VarianceJournalLine Create(
        Guid tenantId,
        Guid matchId,
        string category,
        long varianceMinorUnits,
        string currency,
        string explanation,
        DateTimeOffset nowUtc)
    {
        return new VarianceJournalLine
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            CashReconciliationMatchId = matchId,
            Category = category.Trim(),
            VarianceMinorUnits = varianceMinorUnits,
            Currency = currency.Trim().ToUpperInvariant(),
            Explanation = explanation.Trim(),
            RecordedAtUtc = nowUtc
        };
    }
}
