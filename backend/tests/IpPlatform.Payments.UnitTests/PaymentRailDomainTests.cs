using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Payments.UnitTests;

public sealed class PaymentRailDomainTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("021000021", "0021")] // JPMorgan Chase valid ABA
    [InlineData("121000248", "0248")] // Wells Fargo valid ABA
    public void AbaRoutingSummary_ValidatesMod10Checksum_AndStoresOnlyLast4(string routing, string expectedLast4)
    {
        var summary = AbaRoutingSummary.FromFullRoutingNumber(routing);
        Assert.Equal(expectedLast4, summary.RoutingLast4);
        Assert.Equal($"*****{expectedLast4}", summary.MaskedDisplay);
    }

    [Theory]
    [InlineData("021000022")] // Bad checksum digit
    [InlineData("12345678")]  // Too short
    [InlineData("02100002A")] // Non-numeric
    public void AbaRoutingSummary_RejectsInvalidRoutingNumbers(string invalidRouting)
    {
        Assert.Throws<DomainException>(() => AbaRoutingSummary.FromFullRoutingNumber(invalidRouting));
    }

    [Theory]
    [InlineData("PPD")]
    [InlineData("WEB")]
    [InlineData("TEL")]
    public void AchSecCode_ForbidsConsumerSecCodes(string consumerSec)
    {
        var ex = Assert.Throws<DomainException>(() => AchSecCode.Create(consumerSec));
        Assert.Equal("CONSUMER_SEC_CODE_FORBIDDEN", ex.Code);
    }

    [Theory]
    [InlineData("CCD", "CCD")]
    [InlineData("ctx", "CTX")]
    public void AchSecCode_AcceptsCorporateB2BCodes(string raw, string expected)
    {
        Assert.Equal(expected, AchSecCode.Create(raw).Value);
    }

    [Fact]
    public void RegisterCard_RejectsRawPanSequence()
    {
        var ex = Assert.Throws<DomainException>(() =>
            TenantPaymentInstrument.RegisterCard(
                Guid.CreateVersion7(),
                "pm_4111111111111111",
                "VISA",
                "1111",
                12,
                2029,
                isDefault: true,
                NowUtc));

        Assert.Equal("RAW_PAN_FORBIDDEN", ex.Code);
    }

    [Fact]
    public void MicroDeposits_LocksPermanentlyAfterThreeFailedAttempts()
    {
        var bank = TenantPaymentInstrument.RegisterBankAch(
            Guid.CreateVersion7(),
            "ba_tok_acme_001",
            "SVB Commercial",
            "021000021",
            "6789",
            instantVerified: false,
            isDefault: true,
            NowUtc);

        Assert.Equal(InstrumentVerificationStatus.MICRO_DEPOSITS_SENT, bank.VerificationStatus);
        Assert.False(bank.VerifyMicroDeposits(10, 20, NowUtc));
        Assert.Equal(1, bank.FailedVerifyAttempts);
        Assert.False(bank.VerifyMicroDeposits(11, 22, NowUtc));
        Assert.Equal(2, bank.FailedVerifyAttempts);
        Assert.False(bank.VerifyMicroDeposits(12, 23, NowUtc));
        Assert.Equal(3, bank.FailedVerifyAttempts);
        Assert.Equal(InstrumentVerificationStatus.VERIFICATION_LOCKED, bank.VerificationStatus);

        var ex = Assert.Throws<DomainException>(() => bank.VerifyMicroDeposits(32, 45, NowUtc));
        Assert.Equal("INSTRUMENT_VERIFICATION_LOCKED", ex.Code);
    }

    [Fact]
    public void MicroDeposits_AcceptsMatchingAmountsInEitherOrder()
    {
        var bank = TenantPaymentInstrument.RegisterBankAch(
            Guid.CreateVersion7(),
            "ba_tok_acme_002",
            "SVB Commercial",
            "021000021",
            "6789",
            instantVerified: false,
            isDefault: true,
            NowUtc);

        Assert.True(bank.VerifyMicroDeposits(45, 32, NowUtc));
        Assert.Equal(InstrumentVerificationStatus.VERIFIED, bank.VerificationStatus);
    }

    [Fact]
    public void CardInstruction_AuthCaptureDisputeLifecycle_EnforcesStateMachine()
    {
        var instruction = PaymentInstruction.CreateForCard(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            renewalOrderId: Guid.CreateVersion7(),
            invoiceId: Guid.CreateVersion7(),
            invoiceKind: "RENEWAL",
            PaymentDirection.INBOUND_COLLECTION,
            Money.Usd(175_000),
            NowUtc);

        var (authKey, authAttempt) = instruction.BeginCardAuthorize(NowUtc);
        Assert.EndsWith(":AUTH:1", authKey.Value);
        Assert.Equal(PaymentInstructionStatus.AUTHORIZING, instruction.Status);

        instruction.MarkCardAuthorized(authAttempt, "pi_test_001", "847291", NowUtc.AddDays(7), NowUtc);
        Assert.Equal(PaymentInstructionStatus.AUTHORIZED, instruction.Status);

        var (capKey, _) = instruction.BeginCardCapture(NowUtc.AddHours(1));
        Assert.EndsWith(":CAPTURE:1", capKey.Value);
        Assert.Equal(PaymentInstructionStatus.CAPTURING, instruction.Status);

        instruction.MarkCardCaptured("pi_test_001", 5_105L, "CAP-001", NowUtc.AddHours(1));
        Assert.Equal(PaymentInstructionStatus.CAPTURED, instruction.Status);

        instruction.MarkDisputed("fraudulent", 1_500L, "Cardholder dispute", NowUtc.AddDays(2));
        Assert.Equal(PaymentInstructionStatus.DISPUTED, instruction.Status);
        Assert.Equal(1_500L, instruction.DisputeFeeMinorUnits);
    }

    [Fact]
    public void AchInstruction_EnforcesMaxTwoR01Retries_AndBlocksR29Reinitiation()
    {
        var instruction = PaymentInstruction.CreateForAch(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            renewalOrderId: Guid.CreateVersion7(),
            invoiceId: null,
            invoiceKind: null,
            PaymentDirection.INBOUND_COLLECTION,
            AchSecCode.Ccd,
            Money.Usd(375_000),
            NowUtc);

        // Attempt 1 -> R01
        var (_, att1) = instruction.BeginAchSubmit(NowUtc);
        instruction.MarkAchAcceptedByOdfi(att1, "ach_01", "021000020000001", NowUtc);
        Assert.Equal(PaymentInstructionStatus.ACCEPTED_BY_ODFI, instruction.Status);
        instruction.MarkAchReturned(AchReturnReason.Parse("R01"), "Insufficient Funds", NowUtc.AddDays(1));

        // Controlled Retry #1 (Attempt 2) -> R01
        instruction.PrepareControlledRetry("ops-1", Roles.PlatformOps, NowUtc.AddDays(2));
        var (_, att2) = instruction.BeginAchSubmit(NowUtc.AddDays(2));
        instruction.MarkAchAcceptedByOdfi(att2, "ach_02", "021000020000002", NowUtc.AddDays(2));
        instruction.MarkAchReturned(AchReturnReason.Parse("R01"), "Insufficient Funds", NowUtc.AddDays(3));

        // Controlled Retry #2 (Attempt 3) -> R01
        instruction.PrepareControlledRetry("ops-1", Roles.PlatformOps, NowUtc.AddDays(4));
        var (_, att3) = instruction.BeginAchSubmit(NowUtc.AddDays(4));
        instruction.MarkAchAcceptedByOdfi(att3, "ach_03", "021000020000003", NowUtc.AddDays(4));
        instruction.MarkAchReturned(AchReturnReason.Parse("R01"), "Insufficient Funds", NowUtc.AddDays(5));

        // 3rd retry (Attempt 4) must be rejected per NACHA rules!
        var limitEx = Assert.Throws<DomainException>(() =>
            instruction.PrepareControlledRetry("ops-1", Roles.PlatformOps, NowUtc.AddDays(6)));
        Assert.Equal("NACHA_RETRY_LIMIT_EXCEEDED", limitEx.Code);

        // Separate instruction returning R29 must block even the first retry!
        var r29Inst = PaymentInstruction.CreateForAch(
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            renewalOrderId: Guid.CreateVersion7(),
            invoiceId: null,
            invoiceKind: null,
            PaymentDirection.INBOUND_COLLECTION,
            AchSecCode.Ctx,
            Money.Usd(200_000),
            NowUtc);
        var (_, r29Att) = r29Inst.BeginAchSubmit(NowUtc);
        r29Inst.MarkAchAcceptedByOdfi(r29Att, "ach_r29", "021000020000004", NowUtc);
        r29Inst.MarkAchReturned(AchReturnReason.Parse("R29"), "Corporate Debit Filter Block", NowUtc.AddDays(1));

        var r29Ex = Assert.Throws<DomainException>(() =>
            r29Inst.PrepareControlledRetry("ops-1", Roles.PlatformOps, NowUtc.AddDays(2)));
        Assert.Equal("ACH_R29_REINITIATION_FORBIDDEN", r29Ex.Code);
    }
}
