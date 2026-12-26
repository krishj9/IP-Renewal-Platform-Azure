using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

public sealed class Bai2StatementFile : AggregateRoot<Guid>
{
    private readonly List<Bai2TransactionLine> _lines = [];

    public Guid TenantId { get; private set; }
    public string SenderId { get; private set; } = string.Empty;
    public string ReceiverId { get; private set; } = string.Empty;
    public string FileId { get; private set; } = string.Empty;
    public DateOnly AsOfDate { get; private set; }
    public string FileSha256 { get; private set; } = string.Empty;
    public long OpeningLedgerMinorUnits { get; private set; }
    public long ClosingLedgerMinorUnits { get; private set; }
    public long TotalCreditsMinorUnits { get; private set; }
    public long TotalDebitsMinorUnits { get; private set; }
    public long FileControlTotalMinorUnits { get; private set; }
    public int RecordCount { get; private set; }
    public string Currency { get; private set; } = "USD";
    public DateTimeOffset IngestedAtUtc { get; private set; }
    public IReadOnlyCollection<Bai2TransactionLine> Lines => _lines.AsReadOnly();

    private Bai2StatementFile()
    {
    }

    public static Bai2StatementFile Create(
        Guid tenantId,
        string senderId,
        string receiverId,
        string fileId,
        DateOnly asOfDate,
        string fileSha256,
        long openingLedgerMinorUnits,
        long closingLedgerMinorUnits,
        long totalCreditsMinorUnits,
        long totalDebitsMinorUnits,
        long fileControlTotalMinorUnits,
        int recordCount,
        string currency,
        DateTimeOffset nowUtc)
    {
        if (checked(openingLedgerMinorUnits + totalCreditsMinorUnits - totalDebitsMinorUnits) != closingLedgerMinorUnits)
        {
            throw new DomainException(
                "BAI2_CONTROL_TOTAL_MISMATCH",
                $"BAI2 account ledger does not balance: Opening ({openingLedgerMinorUnits}) + Credits ({totalCreditsMinorUnits}) - Debits ({totalDebitsMinorUnits}) != Closing ({closingLedgerMinorUnits}).",
                httpStatusCode: 422);
        }

        return new Bai2StatementFile
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            SenderId = senderId.Trim(),
            ReceiverId = receiverId.Trim(),
            FileId = fileId.Trim(),
            AsOfDate = asOfDate,
            FileSha256 = fileSha256.Trim().ToLowerInvariant(),
            OpeningLedgerMinorUnits = openingLedgerMinorUnits,
            ClosingLedgerMinorUnits = closingLedgerMinorUnits,
            TotalCreditsMinorUnits = totalCreditsMinorUnits,
            TotalDebitsMinorUnits = totalDebitsMinorUnits,
            FileControlTotalMinorUnits = fileControlTotalMinorUnits,
            RecordCount = recordCount,
            Currency = currency.Trim().ToUpperInvariant(),
            IngestedAtUtc = nowUtc
        };
    }

    public Bai2TransactionLine AddLine(
        string accountNumberMasked,
        string typeCode,
        Bai2TransactionDirection direction,
        Money amount,
        string bankReference,
        string customerReference,
        string remittanceText)
    {
        var line = Bai2TransactionLine.Create(
            Id,
            TenantId,
            accountNumberMasked,
            typeCode,
            direction,
            amount,
            bankReference,
            customerReference,
            remittanceText);
        _lines.Add(line);
        return line;
    }
}

public sealed class CashReconciliationMatch : AggregateRoot<Guid>
{
    private readonly List<VarianceJournalLine> _varianceLines = [];

    public Guid TenantId { get; private set; }
    public Guid? RenewalOrderId { get; private set; }
    public Guid? PaymentInstructionId { get; private set; }
    public Guid Bai2LineId { get; private set; }
    public Guid? ReceiptDocumentId { get; private set; }
    public Bai2LineMatchStatus MatchMode { get; private set; }
    public long ObligationMinorUnits { get; private set; }
    public long BankSettledMinorUnits { get; private set; }
    public long VarianceMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public DateTimeOffset ReconciledAtUtc { get; private set; }
    public IReadOnlyCollection<VarianceJournalLine> VarianceLines => _varianceLines.AsReadOnly();

    private CashReconciliationMatch()
    {
    }

    public static CashReconciliationMatch Create(
        Guid tenantId,
        Guid? renewalOrderId,
        Guid? paymentInstructionId,
        Guid bai2LineId,
        Guid? receiptDocumentId,
        Bai2LineMatchStatus matchMode,
        long obligationMinorUnits,
        long bankSettledMinorUnits,
        string currency,
        DateTimeOffset nowUtc,
        string? varianceExplanation = null)
    {
        var id = Guid.CreateVersion7();
        var variance = checked(bankSettledMinorUnits - obligationMinorUnits);
        var match = new CashReconciliationMatch
        {
            Id = id,
            TenantId = tenantId,
            RenewalOrderId = renewalOrderId,
            PaymentInstructionId = paymentInstructionId,
            Bai2LineId = bai2LineId,
            ReceiptDocumentId = receiptDocumentId,
            MatchMode = matchMode,
            ObligationMinorUnits = obligationMinorUnits,
            BankSettledMinorUnits = bankSettledMinorUnits,
            VarianceMinorUnits = variance,
            Currency = currency.Trim().ToUpperInvariant(),
            ReconciledAtUtc = nowUtc
        };

        if (variance != 0)
        {
            match._varianceLines.Add(VarianceJournalLine.Create(
                tenantId,
                id,
                "BANK_WIRE_OR_FX_VARIANCE",
                variance,
                match.Currency,
                varianceExplanation ?? $"Bounded bank/FX settlement variance of {variance} minor units booked explicitly.",
                nowUtc));
        }

        return match;
    }
}

public sealed class SuspenseLedgerEntry : AggregateRoot<Guid>
{
    public Guid TenantId { get; private set; }
    public Guid Bai2LineId { get; private set; }
    public Guid? ExceptionTicketId { get; private set; }
    public SuspenseEntryType SuspenseType { get; private set; }
    public Money Amount { get; private set; } = Money.Zero("USD");
    public SuspenseEntryStatus Status { get; private set; }
    public string Reason { get; private set; } = string.Empty;
    public string? ResolutionNotes { get; private set; }
    public string? ResolvedByActorId { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? ResolvedAtUtc { get; private set; }

    private SuspenseLedgerEntry()
    {
    }

    public static SuspenseLedgerEntry Open(
        Guid tenantId,
        Guid bai2LineId,
        Guid? exceptionTicketId,
        SuspenseEntryType suspenseType,
        Money amount,
        string reason,
        DateTimeOffset nowUtc)
    {
        return new SuspenseLedgerEntry
        {
            Id = Guid.CreateVersion7(),
            TenantId = tenantId,
            Bai2LineId = bai2LineId,
            ExceptionTicketId = exceptionTicketId,
            SuspenseType = suspenseType,
            Amount = amount,
            Status = SuspenseEntryStatus.OPEN,
            Reason = reason.Trim(),
            CreatedAtUtc = nowUtc
        };
    }

    public void AttachTicket(Guid ticketId) => ExceptionTicketId = ticketId;

    public void Resolve(SuspenseEntryStatus targetStatus, string notes, string actorId, string actorRole, DateTimeOffset nowUtc)
    {
        if (actorRole is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Resolving Suspense Ledger entries requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        if (Status != SuspenseEntryStatus.OPEN)
        {
            throw new DomainException("SUSPENSE_ALREADY_RESOLVED", $"Suspense entry is already '{Status}'.", 409);
        }

        if (targetStatus is not (SuspenseEntryStatus.ALLOCATED or SuspenseEntryStatus.WRITTEN_OFF))
        {
            throw new DomainException("INVALID_SUSPENSE_RESOLUTION", "Suspense resolution must be ALLOCATED or WRITTEN_OFF.", 400);
        }

        Status = targetStatus;
        ResolutionNotes = string.IsNullOrWhiteSpace(notes) ? $"Marked {targetStatus}." : notes.Trim();
        ResolvedByActorId = actorId.Trim();
        ResolvedAtUtc = nowUtc;
    }
}
