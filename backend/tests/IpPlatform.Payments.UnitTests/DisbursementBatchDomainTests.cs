using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Payments.UnitTests;

public sealed class DisbursementBatchDomainTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 26, 15, 30, 0, TimeSpan.Zero);

    [Fact]
    public void NachaEntryHash_WrapsPastTenDigitsPerNachaSpecification()
    {
        // Two 8-digit prefixes summing to 10_000_000_123 -> rightmost 10 digits = 0000000123
        var prefixes = Enumerable.Repeat("50000000", 200).Append("00000123");
        var hash = NachaEntryHash.Compute(prefixes);
        Assert.Equal("0000000123", hash.Value);
    }

    [Fact]
    public void NachaTraceNumber_FormatsExact15Digits()
    {
        var trace = NachaTraceNumber.Create("02100002", 42);
        Assert.Equal("021000020000042", trace.Value);
        Assert.Equal("0000042", trace.SequenceLast7);
    }

    [Fact]
    public void FileIdModifier_SequencesAZThen09_AndRejectsOverflow()
    {
        Assert.Equal('A', FileIdModifier.ForDailyIndex(0).Value);
        Assert.Equal('Z', FileIdModifier.ForDailyIndex(25).Value);
        Assert.Equal('0', FileIdModifier.ForDailyIndex(26).Value);
        Assert.Equal('9', FileIdModifier.ForDailyIndex(35).Value);
        Assert.Throws<DomainException>(() => FileIdModifier.ForDailyIndex(36));
    }

    [Fact]
    public void DisbursementBatch_DetectsAckOverdueAfter45Minutes_AndIsolatesReturnedItem()
    {
        var tenantId = Guid.CreateVersion7();
        var batch = DisbursementBatch.Assemble(
            tenantId,
            "NACH-20261226-A-001",
            DisbursementBatchRail.NACHA_ACH,
            "CCD",
            new DateOnly(2026, 12, 26),
            FileIdModifier.Create('A'),
            "USD",
            [
                (null, Guid.CreateVersion7(), "ord1:1", "021000020000001", Money.Usd(175_000)),
                (null, Guid.CreateVersion7(), "ord2:1", "021000020000002", Money.Usd(200_000))
            ],
            NowUtc);

        Assert.Equal(375_000L, batch.TotalCreditMinorUnits);
        batch.MarkGenerated(new string('a', 64), "0014200002", 375_000L);
        batch.MarkUploaded("NACHA_CCD.ach.pgp", new string('b', 64), "fp1234", NowUtc);

        Assert.False(batch.IsAckOverdue(NowUtc.AddMinutes(44)));
        Assert.True(batch.IsAckOverdue(NowUtc.AddMinutes(46)));

        batch.ApplyFunctionalAck(true, "Accepted by ODFI", NowUtc.AddMinutes(10));
        Assert.Equal(DisbursementBatchStatus.ACCEPTED_BY_BANK, batch.Status);

        var returned = batch.ApplyItemReturn("021000020000002", "R02", "Account Closed");
        Assert.NotNull(returned);
        Assert.Equal(DisbursementBatchItemStatus.RETURNED, returned!.Status);
        Assert.Equal(DisbursementBatchStatus.PARTIALLY_SETTLED, batch.Status);
    }
}
