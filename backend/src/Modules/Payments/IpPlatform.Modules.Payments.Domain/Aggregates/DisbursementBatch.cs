using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Entities;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;

namespace IpPlatform.Modules.Payments.Domain.Aggregates;

/// <summary>
/// Aggregate root for PGP-encrypted SFTP disbursement file batches (94-char NACHA CCD/CTX and Commercial Virtual Card).
/// Enforces exact minor-unit control totals, unique daily FileIdModifier, and Golden Rule #3 (no auto-reupload on missing ack).
/// </summary>
public sealed class DisbursementBatch : AggregateRoot<Guid>
{
    public static readonly TimeSpan AckTimeoutWindow = TimeSpan.FromMinutes(45);

    private readonly List<DisbursementBatchItem> _items = [];

    public Guid TenantId { get; private set; }
    public string BatchNumber { get; private set; } = string.Empty;
    public DisbursementBatchRail Rail { get; private set; }
    public string? SecCode { get; private set; }
    public DateOnly FileDate { get; private set; }
    public char FileIdModifier { get; private set; }
    public string EncryptedFileName { get; private set; } = string.Empty;
    public string PlaintextSha256 { get; private set; } = string.Empty;
    public string CiphertextSha256 { get; private set; } = string.Empty;
    public string? RecipientPgpFingerprint { get; private set; }
    public int RecordCount { get; private set; }
    public string? EntryHash { get; private set; }
    public long TotalDebitMinorUnits { get; private set; }
    public long TotalCreditMinorUnits { get; private set; }
    public string Currency { get; private set; } = "USD";
    public DisbursementBatchStatus Status { get; private set; }
    public string? AckDetail { get; private set; }
    public DateTimeOffset CreatedAtUtc { get; private set; }
    public DateTimeOffset? UploadedAtUtc { get; private set; }
    public DateTimeOffset? AckedAtUtc { get; private set; }
    public IReadOnlyCollection<DisbursementBatchItem> Items => _items.AsReadOnly();

    private DisbursementBatch()
    {
    }

    private DisbursementBatch(
        Guid id,
        Guid tenantId,
        string batchNumber,
        DisbursementBatchRail rail,
        string? secCode,
        DateOnly fileDate,
        char fileIdModifier,
        string currency,
        DateTimeOffset createdAtUtc) : base(id)
    {
        TenantId = tenantId;
        BatchNumber = batchNumber;
        Rail = rail;
        SecCode = secCode;
        FileDate = fileDate;
        FileIdModifier = fileIdModifier;
        Currency = currency;
        Status = DisbursementBatchStatus.ASSEMBLING;
        CreatedAtUtc = createdAtUtc;
    }

    public static DisbursementBatch Assemble(
        Guid tenantId,
        string batchNumber,
        DisbursementBatchRail rail,
        string? secCode,
        DateOnly fileDate,
        FileIdModifier modifier,
        string currency,
        IReadOnlyList<(Guid? PaymentInstructionId, Guid RenewalOrderId, string IdempotencyKey, string TraceNumber, Money Amount)> entries,
        DateTimeOffset nowUtc)
    {
        if (tenantId == Guid.Empty)
        {
            throw new DomainException("INVALID_TENANT_ID", "Tenant ID is required.");
        }

        if (entries.Count == 0)
        {
            throw new DomainException("EMPTY_DISBURSEMENT_BATCH", "Disbursement batch requires at least one APPROVED item.");
        }

        var batchId = Guid.CreateVersion7();
        var batch = new DisbursementBatch(
            batchId,
            tenantId,
            batchNumber.Trim(),
            rail,
            rail == DisbursementBatchRail.NACHA_ACH ? AchSecCode.Create(secCode).Value : null,
            fileDate,
            modifier.Value,
            currency.Trim().ToUpperInvariant(),
            nowUtc);

        long totalCredit = 0;
        for (var i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            if (!string.Equals(e.Amount.Currency, batch.Currency, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException("MIXED_BATCH_CURRENCY", "All items in a disbursement batch must share the same currency.");
            }

            var item = DisbursementBatchItem.Create(
                tenantId,
                batchId,
                e.PaymentInstructionId,
                e.RenewalOrderId,
                e.IdempotencyKey,
                e.TraceNumber,
                i + 1,
                e.Amount);
            batch._items.Add(item);
            totalCredit = checked(totalCredit + e.Amount.AmountMinorUnits);
        }

        batch.RecordCount = entries.Count;
        batch.TotalCreditMinorUnits = totalCredit;
        batch.TotalDebitMinorUnits = 0;
        return batch;
    }

    public void MarkGenerated(string plaintextSha256, string? entryHash, long controlTotalMinorUnits)
    {
        if (controlTotalMinorUnits != TotalCreditMinorUnits)
        {
            throw new DomainException(
                "BATCH_CONTROL_TOTAL_MISMATCH",
                $"Generated file control total ({controlTotalMinorUnits}) does not match staged items sum ({TotalCreditMinorUnits}).",
                httpStatusCode: 500);
        }

        PlaintextSha256 = plaintextSha256;
        EntryHash = entryHash;
        Status = DisbursementBatchStatus.GENERATED;
    }

    public void MarkUploaded(
        string encryptedFileName,
        string ciphertextSha256,
        string recipientFingerprint,
        DateTimeOffset uploadedAtUtc)
    {
        if (Status != DisbursementBatchStatus.GENERATED)
        {
            throw new DomainException(
                "INVALID_BATCH_STATE",
                $"Cannot mark batch uploaded from status '{Status}'.",
                httpStatusCode: 409);
        }

        EncryptedFileName = encryptedFileName;
        CiphertextSha256 = ciphertextSha256;
        RecipientPgpFingerprint = recipientFingerprint;
        UploadedAtUtc = uploadedAtUtc;
        Status = DisbursementBatchStatus.UPLOADED_AWAITING_ACK;

        foreach (var item in _items)
        {
            item.MarkUploaded();
        }
    }

    public void ApplyFunctionalAck(bool accepted, string detail, DateTimeOffset ackedAtUtc)
    {
        AckedAtUtc = ackedAtUtc;
        AckDetail = detail;

        if (accepted)
        {
            Status = DisbursementBatchStatus.ACCEPTED_BY_BANK;
            foreach (var item in _items)
            {
                item.MarkAccepted();
            }
        }
        else
        {
            Status = DisbursementBatchStatus.REJECTED_SYNTAX;
            foreach (var item in _items)
            {
                item.MarkRejected(detail);
            }
        }
    }

    public DisbursementBatchItem? ApplyItemReturn(string traceOrIdempotencyKey, string returnCode, string detail)
    {
        var item = FindItem(traceOrIdempotencyKey);
        if (item is null)
        {
            return null;
        }

        item.MarkReturned(returnCode, detail);
        RecomputeSettlementStatus();
        return item;
    }

    public DisbursementBatchItem? ApplyItemSettled(string traceOrIdempotencyKey, string? detail = null)
    {
        var item = FindItem(traceOrIdempotencyKey);
        if (item is null)
        {
            return null;
        }

        item.MarkSettled(detail);
        RecomputeSettlementStatus();
        return item;
    }

    public bool IsAckOverdue(DateTimeOffset nowUtc) =>
        Status == DisbursementBatchStatus.UPLOADED_AWAITING_ACK &&
        UploadedAtUtc.HasValue &&
        (nowUtc - UploadedAtUtc.Value) > AckTimeoutWindow;

    private DisbursementBatchItem? FindItem(string traceOrIdempotencyKey)
    {
        var key = traceOrIdempotencyKey.Trim();
        return _items.FirstOrDefault(i =>
            string.Equals(i.TraceNumber, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(i.IdempotencyKey, key, StringComparison.OrdinalIgnoreCase));
    }

    private void RecomputeSettlementStatus()
    {
        if (_items.All(i => i.Status == DisbursementBatchItemStatus.SETTLED))
        {
            Status = DisbursementBatchStatus.SETTLED;
            return;
        }

        if (_items.Any(i => i.Status is DisbursementBatchItemStatus.RETURNED or DisbursementBatchItemStatus.SETTLED))
        {
            Status = DisbursementBatchStatus.PARTIALLY_SETTLED;
        }
    }
}
