namespace MockBank.Domain.Entities;

public sealed class PositivePayAuthorizedIssue
{
    public Guid Id { get; private set; }
    public string BatchId { get; private set; } = string.Empty;
    public string InstrumentKind { get; private set; } = "CHECK"; // CHECK | ACH_DEBIT_RULE
    public string BankAccountMasked { get; private set; } = "****7766";
    public string SerialOrCompanyId { get; private set; } = string.Empty;
    public string Action { get; private set; } = "ADD";
    public DateOnly IssueDate { get; private set; }
    public long AuthorizedAmountMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string PayeeOrOriginatorName { get; private set; } = string.Empty;
    public string ReferenceKey { get; private set; } = string.Empty;
    public DateTimeOffset IngestedAtUtc { get; private set; }

    private PositivePayAuthorizedIssue() { }

    public static PositivePayAuthorizedIssue Create(
        string batchId,
        string instrumentKind,
        string bankAccountMasked,
        string serialOrCompanyId,
        string action,
        DateOnly issueDate,
        long authorizedAmountMinorUnits,
        string currency,
        string payeeOrOriginatorName,
        string referenceKey,
        DateTimeOffset nowUtc)
    {
        return new PositivePayAuthorizedIssue
        {
            Id = Guid.CreateVersion7(),
            BatchId = batchId,
            InstrumentKind = instrumentKind,
            BankAccountMasked = bankAccountMasked,
            SerialOrCompanyId = serialOrCompanyId,
            Action = action,
            IssueDate = issueDate,
            AuthorizedAmountMinorUnits = authorizedAmountMinorUnits,
            Currency = currency.Trim().ToUpperInvariant(),
            PayeeOrOriginatorName = payeeOrOriginatorName,
            ReferenceKey = referenceKey,
            IngestedAtUtc = nowUtc
        };
    }
}

public sealed class PositivePaySimulatedException
{
    public Guid Id { get; private set; }
    public string BankItemReference { get; private set; } = string.Empty;
    public string InstrumentKind { get; private set; } = "CHECK";
    public string PresentedSerialOrCompanyId { get; private set; } = string.Empty;
    public string PresentedPayeeName { get; private set; } = string.Empty;
    public long PresentedAmountMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string MismatchReason { get; private set; } = "PAYEE_AND_AMOUNT_MISMATCH";
    public DateTimeOffset CutoffAtUtc { get; private set; }
    public string Status { get; private set; } = "PENDING_DECISION"; // PENDING_DECISION | HONORED_PAY | HONORED_RETURN
    public string? DecisionByActorId { get; private set; }
    public string? DecisionNotes { get; private set; }
    public bool ReportedInBai2 { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? DecidedAtUtc { get; private set; }

    private PositivePaySimulatedException() { }

    public static PositivePaySimulatedException Create(
        string bankItemReference,
        string instrumentKind,
        string presentedSerialOrCompanyId,
        string presentedPayeeName,
        long presentedAmountMinorUnits,
        string currency,
        string mismatchReason,
        DateTimeOffset cutoffAtUtc,
        DateTimeOffset nowUtc)
    {
        MinorUnitMoney.Positive(presentedAmountMinorUnits, currency);
        return new PositivePaySimulatedException
        {
            Id = Guid.CreateVersion7(),
            BankItemReference = bankItemReference.Trim(),
            InstrumentKind = instrumentKind.Trim().ToUpperInvariant(),
            PresentedSerialOrCompanyId = presentedSerialOrCompanyId.Trim(),
            PresentedPayeeName = presentedPayeeName.Trim(),
            PresentedAmountMinorUnits = presentedAmountMinorUnits,
            Currency = currency.Trim().ToUpperInvariant(),
            MismatchReason = mismatchReason.Trim().ToUpperInvariant(),
            CutoffAtUtc = cutoffAtUtc,
            Status = "PENDING_DECISION",
            CreatedAtUtc = nowUtc
        };
    }

    public void ApplyDecision(string decision, string actorId, string notes, DateTimeOffset nowUtc)
    {
        var normalized = decision.Trim().ToUpperInvariant();
        if (normalized is not ("PAY" or "RETURN"))
        {
            throw new MockBankException("INVALID_POSITIVE_PAY_DECISION", $"Decision must be PAY or RETURN, got '{decision}'.");
        }

        Status = normalized == "PAY" ? "HONORED_PAY" : "HONORED_RETURN";
        DecisionByActorId = actorId;
        DecisionNotes = notes;
        DecidedAtUtc = nowUtc;
    }

    public void MarkReportedInBai2() => ReportedInBai2 = true;
}
