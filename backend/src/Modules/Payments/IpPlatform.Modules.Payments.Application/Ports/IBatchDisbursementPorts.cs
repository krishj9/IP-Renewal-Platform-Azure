using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Application.Ports;

public sealed record NachaEntryInstruction(
    Guid RenewalOrderId,
    string IdempotencyKey,
    string ReceivingDfiRouting9Digits,
    string ReceivingAccountNumber,
    string ReceivingCompanyName,
    string IdentificationNumber,
    Money Amount,
    string TraceNumber,
    string SecCode,
    IReadOnlyList<string> AddendaLines);

public sealed record VirtualCardBatchInstruction(
    int SequenceNumber,
    Guid RenewalOrderId,
    Guid TenantId,
    string IdempotencyKey,
    string PayeeVendorId,
    string AllowedMcc,
    Money ExactCapAmount,
    DateOnly ValidFrom,
    DateOnly ValidUntil,
    string OfficialNumberOrRef,
    string WindowLabel);

public sealed record GeneratedBatchFile(
    string BatchId,
    string PlaintextFileName,
    byte[] PlaintextUtf8Bytes,
    string PlaintextSha256Hex,
    int RecordCount,
    Money ControlTotal,
    string? ControlHash);

public interface IBatchFileGenerator<in TInstruction>
{
    GeneratedBatchFile Generate(
        string batchId,
        char fileIdModifier,
        DateTimeOffset generatedAtUtc,
        IReadOnlyList<TInstruction> instructions);
}

public sealed record EncryptedBatchPayload(
    string EncryptedFileName,
    byte[] CiphertextBytes,
    string CiphertextSha256Hex,
    string KeyVaultSigningKeyId,
    string RecipientPublicKeyFingerprint);

public interface IPgpCryptoService
{
    Task<EncryptedBatchPayload> EncryptAndSignAsync(
        string plaintextFileName,
        ReadOnlyMemory<byte> plaintextBytes,
        string recipientKeyAlias,
        CancellationToken ct = default);

    Task<byte[]> DecryptAndVerifySignatureAsync(
        ReadOnlyMemory<byte> ciphertextBytes,
        string expectedSenderKeyAlias,
        CancellationToken ct = default);

    Task<EncryptedBatchPayload> EncryptAsBankForInboundAsync(
        string plaintextFileName,
        ReadOnlyMemory<byte> plaintextBytes,
        CancellationToken ct = default);
}

public interface IBankSftpTransport
{
    Task UploadAtomicWithChecksumAsync(
        string targetSubDirectory,
        EncryptedBatchPayload payload,
        CancellationToken ct = default);

    Task<IReadOnlyList<string>> ListInboundFilesAsync(
        string inboundSubDirectory,
        string fileExtensionFilter,
        CancellationToken ct = default);

    Task<byte[]> DownloadAndArchiveAsync(
        string inboundFilePath,
        string archiveSubDirectory,
        CancellationToken ct = default);

    Task<bool> FileExistsAsync(string relativeFilePath, CancellationToken ct = default);
    Task<byte[]> ReadFileRawAsync(string relativeFilePath, CancellationToken ct = default);
}

public interface IDisbursementBatchRepository : IRepository<DisbursementBatch, Guid>
{
    Task<IReadOnlyList<DisbursementBatch>> ListByTenantAsync(Guid tenantId, CancellationToken ct = default);
    Task<int> CountForDateAsync(Guid tenantId, DisbursementBatchRail rail, DateOnly fileDate, CancellationToken ct = default);
    Task<DisbursementBatch?> GetByBatchNumberAsync(string batchNumber, Guid tenantId, CancellationToken ct = default);
    Task<DisbursementBatch?> GetByTraceOrIdempotencyKeyAsync(string key, CancellationToken ct = default);
}
