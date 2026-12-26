using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Docketing.Domain.Aggregates;
using IpPlatform.Modules.Docketing.Domain.Enums;
using IpPlatform.Modules.Docketing.Domain.ValueObjects;
using Xunit;

namespace IpPlatform.Docketing.UnitTests;

public sealed class DocketingDomainTests
{
    private static readonly Guid TenantId = Guid.CreateVersion7();
    private static readonly DateTimeOffset NowUtc = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);
    private const string ValidSha256 = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    [Theory]
    [InlineData("")]
    [InlineData("U")]
    [InlineData("USA")]
    [InlineData("12")]
    public void JurisdictionCode_RejectsInvalidValues(string invalid)
    {
        var ex = Assert.Throws<DomainException>(() => JurisdictionCode.Create(invalid));
        Assert.Equal("INVALID_JURISDICTION", ex.Code);
    }

    [Fact]
    public void IpAsset_RejectsFilingDateAfterGrantDate()
    {
        var ex = Assert.Throws<DomainException>(() => IpAsset.Create(
            TenantId,
            AssetType.PATENT,
            JurisdictionCode.Create("US"),
            "Test Patent",
            "US111",
            new DateOnly(2025, 1, 1),
            new DateOnly(2025, 1, 2),
            NowUtc));

        Assert.Equal("INVALID_FILING_DATE", ex.Code);
    }

    [Fact]
    public void DocketEvent_Verify_TransitionsOnce_AndRejectsSecondVerify()
    {
        var window = DeadlineWindow.Create(
            new DateOnly(2029, 1, 1),
            new DateOnly(2029, 7, 1),
            new DateOnly(2029, 7, 2),
            new DateOnly(2030, 1, 2));

        var docketEvent = DocketEvent.CreateUnverified(
            TenantId,
            Guid.CreateVersion7(),
            DocketEventType.MAINTENANCE_FEE,
            "US-3.5YR",
            window,
            RuleVersion.Create("US-PAT-MAINT-V1"),
            NowUtc);

        docketEvent.Verify("ip-manager-1", NowUtc.AddMinutes(5));

        Assert.Equal(VerificationStatus.VERIFIED, docketEvent.VerificationStatus);
        Assert.Equal("ip-manager-1", docketEvent.VerifiedByActorId);
        Assert.NotNull(docketEvent.VerifiedAtUtc);

        var ex = Assert.Throws<DomainException>(() => docketEvent.Verify("ip-manager-2", NowUtc.AddMinutes(10)));
        Assert.Equal("ALREADY_VERIFIED", ex.Code);
        Assert.Equal(409, ex.HttpStatusCode);
    }

    [Fact]
    public void DocumentAttachment_SanitizesPathTraversal_AndValidatesPdfConstraints()
    {
        var doc = DocumentAttachment.Create(
            Guid.CreateVersion7(),
            TenantId,
            DocumentOwnerType.ASSET,
            Guid.CreateVersion7(),
            "../../etc/grant-cert.pdf",
            "application/pdf",
            1024,
            "http://127.0.0.1:10000/devstoreaccount1/ip-documents/tenants/abc/asset/1.pdf",
            ValidSha256,
            "ip-manager",
            NowUtc);

        Assert.Equal("grant-cert.pdf", doc.FileName);

        var badType = Assert.Throws<DomainException>(() => DocumentAttachment.Create(
            Guid.CreateVersion7(),
            TenantId,
            DocumentOwnerType.ASSET,
            Guid.CreateVersion7(),
            "image.png",
            "image/png",
            1024,
            "http://example.com/blob",
            ValidSha256,
            "ip-manager",
            NowUtc));
        Assert.Equal("INVALID_CONTENT_TYPE", badType.Code);

        var badHash = Assert.Throws<DomainException>(() => DocumentAttachment.Create(
            Guid.CreateVersion7(),
            TenantId,
            DocumentOwnerType.ASSET,
            Guid.CreateVersion7(),
            "grant.pdf",
            "application/pdf",
            1024,
            "http://example.com/blob",
            "not-a-hash",
            "ip-manager",
            NowUtc));
        Assert.Equal("INVALID_SHA256_HASH", badHash.Code);
    }
}
