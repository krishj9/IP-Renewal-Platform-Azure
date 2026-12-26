using System.Text;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Infrastructure.Bai2;
using IpPlatform.Modules.Payments.Infrastructure.BatchGenerators;
using IpPlatform.Modules.Payments.Infrastructure.Security;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;
using MockBank.Application.Services;
using MockBank.Domain;
using MockBank.Domain.Entities;
using MockBank.Infrastructure.Security;
using MockBank.Infrastructure.Webhooks;
using Xunit;

namespace MockBank.UnitTests;

public sealed class MockBankCoreUnitTests
{
    [Fact]
    public void VaultToken_AndValidators_EnforcePciSafety_AbaMod10_B2bSecCodes_AndMicroDepositLockout()
    {
        var now = DateTimeOffset.UtcNow;

        var panEx = Assert.Throws<MockBankException>(() =>
            BankingValidators.RejectRawPanSequence("4111 1111 1111 1111", "token"));
        Assert.Equal("PCI_RAW_PAN_REJECTED", panEx.Code);

        Assert.Equal("021000021", BankingValidators.ValidateAbaRouting9Digits("021000021"));
        Assert.Throws<MockBankException>(() => BankingValidators.ValidateAbaRouting9Digits("021000022"));

        Assert.Equal("CCD", BankingValidators.ValidateB2bSecCode("ccd"));
        Assert.Equal("CTX", BankingValidators.ValidateB2bSecCode("CTX"));
        Assert.Equal("CONSUMER_SEC_CODE_FORBIDDEN",
            Assert.Throws<MockBankException>(() => BankingValidators.ValidateB2bSecCode("PPD")).Code);

        var bankToken = VaultToken.CreateBankAch("SVB Commercial", "6789", "021000021", instantVerified: false, now);
        Assert.Equal("MICRO_DEPOSITS_SENT", bankToken.VerificationStatus);
        Assert.False(bankToken.VerifyMicroDeposits(10, 20, now));
        Assert.False(bankToken.VerifyMicroDeposits(11, 21, now));
        Assert.False(bankToken.VerifyMicroDeposits(12, 22, now));
        Assert.Equal("LOCKED", bankToken.VerificationStatus);
        Assert.Throws<MockBankException>(() => bankToken.VerifyMicroDeposits(32, 45, now));

        var bankTokenOk = VaultToken.CreateBankAch("SVB Commercial", "6789", "021000021", instantVerified: false, now);
        Assert.True(bankTokenOk.VerifyMicroDeposits(45, 32, now));
        Assert.Equal("VERIFIED", bankTokenOk.VerificationStatus);
    }

    [Fact]
    public void GatewayCharge_EnforcesIdempotencyConflict_CaptureWithFeeVariance_AndRefunds()
    {
        var now = DateTimeOffset.UtcNow;
        var charge = GatewayCharge.Authorize(
            "ord-1:AUTH:1",
            Guid.CreateVersion7(),
            Guid.CreateVersion7(),
            "pm_cc_test1234",
            MinorUnitMoney.Positive(100_000, "USD"),
            "IP RENEWAL",
            "ord-1",
            MockBehaviorMode.SUCCESS,
            now);

        Assert.Equal("AUTHORIZED", charge.Status);
        charge.EnsureIdempotentMatch("pm_cc_test1234", 100_000, "USD");
        var conflict = Assert.Throws<MockBankException>(() =>
            charge.EnsureIdempotentMatch("pm_cc_test1234", 99_999, "USD"));
        Assert.Equal(409, conflict.HttpStatusCode);

        // 2.9% of 100,000 (=2,900) + 30 + 1,000 fee variance = 3,930
        charge.Capture(100_000, feeVarianceMinorUnits: 1_000, now);
        Assert.Equal("CAPTURED", charge.Status);
        Assert.Equal(3_930L, charge.ProcessorFeeMinorUnits);

        charge.Refund(40_000, now);
        Assert.Equal("PARTIALLY_REFUNDED", charge.Status);
        charge.Refund(60_000, now);
        Assert.Equal("REFUNDED", charge.Status);
        Assert.Throws<MockBankException>(() => charge.Refund(1, now));
    }

    [Fact]
    public void BankBatchFileValidator_ValidatesRealPlatformNachaAndVirtualCardFiles_AndRejectsCorruption()
    {
        var now = new DateTimeOffset(2026, 12, 26, 14, 0, 0, TimeSpan.Zero);
        var nachaGen = new NachaFileGenerator();
        var nachaFile = nachaGen.Generate("NACHA001", 'A', now, [
            new NachaEntryInstruction(
                RenewalOrderId: Guid.CreateVersion7(),
                IdempotencyKey: "ord-a:1",
                ReceivingDfiRouting9Digits: "021000021",
                ReceivingAccountNumber: "1234567890",
                ReceivingCompanyName: "USPTO TREASURY",
                IdentificationNumber: "US10987654",
                Amount: Money.Usd(175_000),
                TraceNumber: "021000020000001",
                SecCode: "CCD",
                AddendaLines: ["REF*IK*ord-a:1*ORD*001\\"]),
            new NachaEntryInstruction(
                RenewalOrderId: Guid.CreateVersion7(),
                IdempotencyKey: "ord-b:1",
                ReceivingDfiRouting9Digits: "121000358",
                ReceivingAccountNumber: "9876543210",
                ReceivingCompanyName: "EPO TREASURY",
                IdentificationNumber: "EP9876543",
                Amount: Money.Usd(120_000),
                TraceNumber: "021000020000002",
                SecCode: "CCD",
                AddendaLines: ["REF*IK*ord-b:1*ORD*002\\"])
        ]);

        var validator = new BankBatchFileValidator();
        var plain = Encoding.ASCII.GetString(nachaFile.PlaintextUtf8Bytes);
        var valid = validator.ValidateNacha(plain, "NACHA001");
        Assert.True(valid.IsValid, valid.ErrorDetail);
        Assert.Equal(2, valid.Entries.Count);
        Assert.Equal(295_000L, valid.TotalCreditMinorUnits);
        Assert.Equal("ORD-A:1", BankBatchFileValidator.ExtractIdempotencyKeyFromAddenda(valid.Entries[0].AddendaText, "fallback"), ignoreCase: true);

        // Corrupt a single digit in the Type 9 trailer -> must reject
        var corrupted = plain.Replace("000000295000", "000000295999");
        var invalid = validator.ValidateNacha(corrupted, "NACHA001");
        Assert.False(invalid.IsValid);

        // Validate Virtual Card H/D/T + SHA-256 detail checksum
        var vcardGen = new VirtualCardBatchFileGenerator();
        var vcardFile = vcardGen.Generate("VCB001", 'A', now, [
            new VirtualCardBatchInstruction(
                1,
                Guid.CreateVersion7(),
                Guid.CreateVersion7(),
                "ord-vc:1",
                "VEN-JP-LAW",
                "8111",
                Money.Usd(225_000),
                new DateOnly(2026, 12, 26),
                new DateOnly(2027, 1, 25),
                "JP-2021-554433",
                "JP-YR-05")
        ]);

        var vcPlain = Encoding.UTF8.GetString(vcardFile.PlaintextUtf8Bytes);
        var vcValid = validator.ValidateVirtualCardBatch(vcPlain, "VCB001");
        Assert.True(vcValid.IsValid, vcValid.ErrorDetail);
        Assert.Single(vcValid.Entries);
        Assert.Equal(225_000L, vcValid.ControlTotalMinorUnits);
    }

    [Fact]
    public void Bai2StatementBuilder_GeneratesStrictAnsiBai2AcceptedByPlatformParser()
    {
        var now = new DateTimeOffset(2026, 12, 26, 16, 0, 0, TimeSpan.Zero);
        var builder = new Bai2StatementBuilder();

        var built = builder.Build(
            asOfDate: new DateOnly(2026, 12, 26),
            openingLedgerMinorUnits: 50_000_000L,
            currency: "USD",
            transactions: [
                new Bai2LineInput("165", true, 50_000L, "BK001", "inv-sw:AUTH:1", "CARD SETTLEMENT", "PROCESSOR_FEE=1480"),
                new Bai2LineInput("455", false, 175_000L, "BK002", "ord-us:1", "CCD USPTO FEE", "TRACE=021000020000001"),
                new Bai2LineInput("495", false, 121_000L, "BK003", "ord-ep:1", "EP WIRE WITH BANK FEE", "CORRESP_FEE=1000"),
                new Bai2LineInput("699", false, 1_500L, "BK004", "NONEREF", "MONTHLY ANALYSIS CHARGE")
            ],
            nowUtc: now);

        Assert.Equal(50_000_000L + 50_000L - 297_500L, built.ClosingLedgerMinorUnits);

        // Parse using the real IP Platform AnsiBai2StatementParser -> zero exceptions!
        var platformParser = new AnsiBai2StatementParser();
        var parsed = platformParser.ParseAndValidate(Guid.CreateVersion7(), built.RawBai2Content, built.FileSha256, now);
        Assert.Equal(4, parsed.Lines.Count);
        Assert.Equal(built.ClosingLedgerMinorUnits, parsed.ClosingLedgerMinorUnits);
        Assert.Contains("CORRESP_FEE=1000", parsed.Lines.Single(l => l.BankReference == "BK003").RemittanceText);
    }

    [Fact]
    public async Task CrossProcessPgp_AndHmacWebhookSignatures_InteroperateBetweenBankAndPlatform()
    {
        // 1. Armored PGP keypairs round-trip both directions
        var (platformPriv, platformPub) = BankPgpService.ExportArmoredRsaKeyPair("platform@ip.local");
        var (bankPriv, bankPub) = BankPgpService.ExportArmoredRsaKeyPair("bank@mock.local");

        var platformPgp = new PgpCryptoService(Options.Create(new PlatformPgpOptions
        {
            PlatformPrivateKeyArmored = platformPriv,
            BankPublicKeyArmored = bankPub
        }));
        var bankPgp = new BankPgpService(Options.Create(new BankPgpOptions
        {
            BankPrivateKeyArmored = bankPriv,
            PlatformPublicKeyArmored = platformPub
        }));

        var outboundPlain = Encoding.UTF8.GetBytes("NACHA-PAYLOAD-TEST");
        var toBank = await platformPgp.EncryptAndSignAsync("batch.ach", outboundPlain, "bank");
        var decryptedByBank = await bankPgp.DecryptAndVerifyPlatformFileAsync(toBank.CiphertextBytes);
        Assert.Equal(outboundPlain, decryptedByBank);

        var inboundPlain = Encoding.UTF8.GetBytes("BAI2-STATEMENT-TEST");
        var toPlatform = await bankPgp.EncryptAndSignForPlatformAsync("stmt.bai2", inboundPlain);
        var decryptedByPlatform = await platformPgp.DecryptAndVerifySignatureAsync(toPlatform.CiphertextBytes, "bank");
        Assert.Equal(inboundPlain, decryptedByPlatform);

        // 2. Deterministic SandboxDevSeed interoperates across independent instances
        var seed = "unit-test-shared-seed-v1";
        var platformSeedPgp = new PgpCryptoService(Options.Create(new PlatformPgpOptions { SandboxDevSeed = seed }));
        var bankSeedPgp = new BankPgpService(Options.Create(new BankPgpOptions { SandboxDevSeed = seed }));
        var seededCipher = await platformSeedPgp.EncryptAndSignAsync("seed.txt", outboundPlain, "bank");
        Assert.Equal(outboundPlain, await bankSeedPgp.DecryptAndVerifyPlatformFileAsync(seededCipher.CiphertextBytes));

        // 3. HMAC-SHA256 webhook signature generated by MockBank passes Platform HmacSha256WebhookVerifier
        var secret = "shared-webhook-secret-test";
        var cfg = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["PaymentWebhooks:DefaultSecret"] = secret })
            .Build();
        var verifier = new HmacSha256WebhookVerifier(cfg);
        var sender = new HmacPlatformWebhookClient(
            new HttpClient(),
            Options.Create(new WebhookSenderOptions { SigningSecret = secret, DeliveryEnabled = false }),
            TimeProvider.System);

        var nowUtc = DateTimeOffset.UtcNow;
        var ts = nowUtc.ToUnixTimeSeconds();
        var body = Encoding.UTF8.GetBytes("{\"eventId\":\"evt_1\",\"eventType\":\"payment.settled\"}");
        var sig = sender.ComputeSignature(ts, body);
        Assert.True(verifier.VerifyHmacSha256("card", ts, body, sig, nowUtc));
    }
}
