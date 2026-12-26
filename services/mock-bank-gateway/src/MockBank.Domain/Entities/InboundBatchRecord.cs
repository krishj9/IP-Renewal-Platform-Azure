namespace MockBank.Domain.Entities;

public sealed class InboundBatchRecord
{
    public Guid Id { get; private set; }
    public string BatchNumber { get; private set; } = string.Empty;
    public string Rail { get; private set; } = string.Empty; // NACHA_ACH | VIRTUAL_CARD
    public string SourceFileName { get; private set; } = string.Empty;
    public string PlaintextSha256 { get; private set; } = string.Empty;
    public string CiphertextSha256 { get; private set; } = string.Empty;
    public string ValidationStatus { get; private set; } = "ACCEPTED"; // ACCEPTED | REJECTED_SYNTAX
    public string? ValidationDetail { get; private set; }
    public string? EntryHash { get; private set; }
    public int ItemCount { get; private set; }
    public long ControlTotalMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public DateTimeOffset ProcessedAtUtc { get; private set; }

    private readonly List<InboundBatchItem> _items = [];
    public IReadOnlyCollection<InboundBatchItem> Items => _items.AsReadOnly();

    private InboundBatchRecord() { }

    public static InboundBatchRecord Create(
        string batchNumber,
        string rail,
        string sourceFileName,
        string plaintextSha256,
        string ciphertextSha256,
        string validationStatus,
        string? validationDetail,
        string? entryHash,
        long controlTotalMinorUnits,
        string currency,
        DateTimeOffset nowUtc)
    {
        return new InboundBatchRecord
        {
            Id = Guid.CreateVersion7(),
            BatchNumber = batchNumber,
            Rail = rail,
            SourceFileName = sourceFileName,
            PlaintextSha256 = plaintextSha256,
            CiphertextSha256 = ciphertextSha256,
            ValidationStatus = validationStatus,
            ValidationDetail = validationDetail,
            EntryHash = entryHash,
            ControlTotalMinorUnits = controlTotalMinorUnits,
            Currency = currency.Trim().ToUpperInvariant(),
            ProcessedAtUtc = nowUtc
        };
    }

    public InboundBatchItem AddItem(
        string traceOrReference,
        string customerReference,
        string payeeName,
        long amountMinorUnits,
        string disposition,
        string? returnCode,
        long settledDeltaMinorUnits,
        string? detail)
    {
        var item = InboundBatchItem.Create(
            Id,
            traceOrReference,
            customerReference,
            payeeName,
            amountMinorUnits,
            Currency,
            disposition,
            returnCode,
            settledDeltaMinorUnits,
            detail);
        _items.Add(item);
        ItemCount = _items.Count;
        return item;
    }
}

public sealed class InboundBatchItem
{
    public Guid Id { get; private set; }
    public Guid BatchRecordId { get; private set; }
    public string TraceOrReference { get; private set; } = string.Empty;
    public string CustomerReference { get; private set; } = string.Empty;
    public string PayeeName { get; private set; } = string.Empty;
    public long AmountMinorUnits { get; private set; }
    public long SettledAmountMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string Disposition { get; private set; } = "SETTLED"; // SETTLED | RETURNED_R01 | RETURNED_R02 | RETURNED_R29 | DECLINED
    public string? ReturnCode { get; private set; }
    public string? Detail { get; private set; }
    public bool ReportedInBai2 { get; private set; }

    private InboundBatchItem() { }

    internal static InboundBatchItem Create(
        Guid batchRecordId,
        string traceOrReference,
        string customerReference,
        string payeeName,
        long amountMinorUnits,
        string currency,
        string disposition,
        string? returnCode,
        long settledDeltaMinorUnits,
        string? detail)
    {
        return new InboundBatchItem
        {
            Id = Guid.CreateVersion7(),
            BatchRecordId = batchRecordId,
            TraceOrReference = traceOrReference,
            CustomerReference = customerReference,
            PayeeName = payeeName,
            AmountMinorUnits = amountMinorUnits,
            SettledAmountMinorUnits = disposition == "SETTLED"
                ? checked(amountMinorUnits + settledDeltaMinorUnits)
                : 0L,
            Currency = currency,
            Disposition = disposition,
            ReturnCode = returnCode,
            Detail = detail
        };
    }

    public void MarkReportedInBai2() => ReportedInBai2 = true;
}
