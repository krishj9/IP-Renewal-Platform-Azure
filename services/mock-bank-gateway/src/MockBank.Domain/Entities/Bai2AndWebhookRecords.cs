namespace MockBank.Domain.Entities;

public sealed class Bai2GeneratedStatement
{
    public Guid Id { get; private set; }
    public string FileId { get; private set; } = string.Empty;
    public string FileName { get; private set; } = string.Empty;
    public DateOnly AsOfDate { get; private set; }
    public long OpeningLedgerMinorUnits { get; private set; }
    public long ClosingLedgerMinorUnits { get; private set; }
    public long TotalCreditsMinorUnits { get; private set; }
    public long TotalDebitsMinorUnits { get; private set; }
    public long FileControlTotalMinorUnits { get; private set; }
    public int TransactionCount { get; private set; }
    public int PhysicalRecordCount { get; private set; }
    public string Currency { get; private set; } = "USD";
    public string FileSha256 { get; private set; } = string.Empty;
    public string RawBai2Content { get; private set; } = string.Empty;
    public DateTimeOffset GeneratedAtUtc { get; private set; }

    private Bai2GeneratedStatement() { }

    public static Bai2GeneratedStatement Create(
        string fileId,
        string fileName,
        DateOnly asOfDate,
        long openingLedgerMinorUnits,
        long closingLedgerMinorUnits,
        long totalCreditsMinorUnits,
        long totalDebitsMinorUnits,
        long fileControlTotalMinorUnits,
        int transactionCount,
        int physicalRecordCount,
        string currency,
        string fileSha256,
        string rawBai2Content,
        DateTimeOffset nowUtc)
    {
        if (checked(openingLedgerMinorUnits + totalCreditsMinorUnits - totalDebitsMinorUnits) != closingLedgerMinorUnits)
        {
            throw new MockBankException(
                "BAI2_LEDGER_IMBALANCE",
                "BAI2 Opening(010) + Credits(100) - Debits(400) must equal Closing(015).",
                500);
        }

        return new Bai2GeneratedStatement
        {
            Id = Guid.CreateVersion7(),
            FileId = fileId,
            FileName = fileName,
            AsOfDate = asOfDate,
            OpeningLedgerMinorUnits = openingLedgerMinorUnits,
            ClosingLedgerMinorUnits = closingLedgerMinorUnits,
            TotalCreditsMinorUnits = totalCreditsMinorUnits,
            TotalDebitsMinorUnits = totalDebitsMinorUnits,
            FileControlTotalMinorUnits = fileControlTotalMinorUnits,
            TransactionCount = transactionCount,
            PhysicalRecordCount = physicalRecordCount,
            Currency = currency.Trim().ToUpperInvariant(),
            FileSha256 = fileSha256,
            RawBai2Content = rawBai2Content,
            GeneratedAtUtc = nowUtc
        };
    }
}

public sealed class OutboundWebhookDelivery
{
    public Guid Id { get; private set; }
    public string EventId { get; private set; } = string.Empty;
    public string Provider { get; private set; } = "card"; // card | ach
    public string EventType { get; private set; } = string.Empty;
    public string TargetPath { get; private set; } = string.Empty;
    public string PayloadJson { get; private set; } = string.Empty;
    public string Status { get; private set; } = "PENDING"; // PENDING | DELIVERED | FAILED
    public int AttemptCount { get; private set; }
    public int? LastHttpStatusCode { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset NextAttemptAtUtc { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? DeliveredAtUtc { get; private set; }

    private OutboundWebhookDelivery() { }

    public static OutboundWebhookDelivery Create(
        string eventId,
        string provider,
        string eventType,
        string payloadJson,
        DateTimeOffset nowUtc)
    {
        var cleanProvider = provider.Trim().ToLowerInvariant();
        return new OutboundWebhookDelivery
        {
            Id = Guid.CreateVersion7(),
            EventId = eventId,
            Provider = cleanProvider,
            EventType = eventType.Trim(),
            TargetPath = $"/api/v1/webhooks/payments/{cleanProvider}",
            PayloadJson = payloadJson,
            Status = "PENDING",
            NextAttemptAtUtc = nowUtc,
            CreatedAtUtc = nowUtc
        };
    }

    public void MarkDelivered(int httpStatusCode, DateTimeOffset nowUtc)
    {
        AttemptCount++;
        LastHttpStatusCode = httpStatusCode;
        LastError = null;
        Status = "DELIVERED";
        DeliveredAtUtc = nowUtc;
    }

    public void MarkAttemptFailed(int? httpStatusCode, string error, DateTimeOffset nowUtc)
    {
        AttemptCount++;
        LastHttpStatusCode = httpStatusCode;
        LastError = error.Length > 500 ? error[..500] : error;
        if (AttemptCount >= 5)
        {
            Status = "FAILED";
        }
        else
        {
            NextAttemptAtUtc = nowUtc.AddSeconds(Math.Min(60, 2 * AttemptCount));
        }
    }
}

public sealed class SimulationSetting
{
    public string ScopeKey { get; private set; } = "DEFAULT"; // DEFAULT | CARD | ACH | SFTP_NACHA | SFTP_VCARD | BAI2
    public string Mode { get; private set; } = nameof(MockBehaviorMode.SUCCESS);
    public long FeeVarianceMinorUnits { get; private set; }
    public int TimeoutDelayMs { get; private set; }
    public DateTimeOffset UpdatedAtUtc { get; private set; }

    private SimulationSetting() { }

    public static SimulationSetting Create(
        string scopeKey,
        MockBehaviorMode mode,
        long feeVarianceMinorUnits,
        int timeoutDelayMs,
        DateTimeOffset nowUtc)
    {
        return new SimulationSetting
        {
            ScopeKey = scopeKey.Trim().ToUpperInvariant(),
            Mode = mode.ToString(),
            FeeVarianceMinorUnits = Math.Max(0L, feeVarianceMinorUnits),
            TimeoutDelayMs = Math.Clamp(timeoutDelayMs, 0, 30_000),
            UpdatedAtUtc = nowUtc
        };
    }

    public void Update(MockBehaviorMode mode, long feeVarianceMinorUnits, int timeoutDelayMs, DateTimeOffset nowUtc)
    {
        Mode = mode.ToString();
        FeeVarianceMinorUnits = Math.Max(0L, feeVarianceMinorUnits);
        TimeoutDelayMs = Math.Clamp(timeoutDelayMs, 0, 30_000);
        UpdatedAtUtc = nowUtc;
    }
}
