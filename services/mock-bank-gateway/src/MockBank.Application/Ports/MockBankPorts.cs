using MockBank.Domain;
using MockBank.Domain.Entities;

namespace MockBank.Application.Ports;

public sealed record EncryptedSftpPayload(
    string FileName,
    byte[] CiphertextBytes,
    string CiphertextSha256Hex,
    string SigningKeyId,
    string RecipientFingerprint);

public sealed record SftpInboundFile(
    string FullPath,
    string FileName,
    byte[] CiphertextBytes,
    string? ExpectedSha256Hex);

public sealed record WebhookDispatchResponse(
    bool Succeeded,
    int? StatusCode,
    string? ErrorDetail);

public sealed class MockBankSftpOptions
{
    public const string SectionName = "Sftp";

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 2222;
    public string Username { get; set; } = "pto_bulk";
    public string Password { get; set; } = "pto_local_pass";
    public string RootDirectory { get; set; } = "/upload";

    // Bank inbound (Platform outbound)
    public string NachaInboundDir { get; set; } = "outbound/nacha";
    public string VirtualCardInboundDir { get; set; } = "outbound/vcard";
    public string PositivePayIssuesInboundDir { get; set; } = "outbound/positive-pay/issues";
    public string PositivePayDecisionsInboundDir { get; set; } = "outbound/positive-pay/decisions";

    // Bank outbound (Platform inbound)
    public string NachaAckOutboundDir { get; set; } = "inbound/nacha/ack";
    public string NachaReturnsOutboundDir { get; set; } = "inbound/nacha/returns";
    public string VirtualCardSettlementOutboundDir { get; set; } = "inbound/vcard/settlement";
    public string PositivePayExceptionsOutboundDir { get; set; } = "inbound/positive-pay/exceptions";
    public string Bai2OutboundDir { get; set; } = "inbound/bai2";

    // Simulator's own archive (isolated from Platform's /upload/archive/)
    public string BankArchiveDir { get; set; } = "mock-bank-archive";

    public bool PollingEnabled { get; set; } = true;
    public int PollIntervalSeconds { get; set; } = 5;
}

public interface IBankPgpService
{
    Task<byte[]> DecryptAndVerifyPlatformFileAsync(ReadOnlyMemory<byte> ciphertextBytes, CancellationToken ct = default);
    Task<EncryptedSftpPayload> EncryptAndSignForPlatformAsync(string plaintextFileName, ReadOnlyMemory<byte> plaintextBytes, CancellationToken ct = default);
}

public interface ISftpFileClient
{
    Task<IReadOnlyList<string>> ListFilesAsync(string subDirectory, string extensionFilter, CancellationToken ct = default);
    Task<SftpInboundFile> DownloadAndArchiveWithChecksumAsync(string remotePath, string archiveSubDirectory, CancellationToken ct = default);
    Task UploadAtomicWithChecksumAsync(string targetSubDirectory, EncryptedSftpPayload payload, CancellationToken ct = default);
    Task<bool> CheckConnectivityAsync(CancellationToken ct = default);
}

public interface IPlatformWebhookClient
{
    string ComputeSignature(long unixTimestampSeconds, ReadOnlySpan<byte> rawUtf8Body);
    Task<WebhookDispatchResponse> PostSignedWebhookAsync(string targetPath, string payloadJson, CancellationToken ct = default);
}

public interface IMockBankStore
{
    Task<VaultToken?> FindTokenAsync(string token, CancellationToken ct = default);
    Task AddTokenAsync(VaultToken token, CancellationToken ct = default);

    Task<GatewayCharge?> FindChargeByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<GatewayCharge?> FindChargeByExternalIdAsync(string externalChargeId, CancellationToken ct = default);
    Task AddChargeAsync(GatewayCharge charge, CancellationToken ct = default);
    Task<IReadOnlyList<GatewayCharge>> ListUnreportedCapturedChargesAsync(CancellationToken ct = default);

    Task<AchTransfer?> FindAchByIdempotencyKeyAsync(string idempotencyKey, CancellationToken ct = default);
    Task<AchTransfer?> FindAchByExternalIdAsync(string externalTransferId, CancellationToken ct = default);
    Task AddAchTransferAsync(AchTransfer transfer, CancellationToken ct = default);
    Task<IReadOnlyList<AchTransfer>> ListPendingAchTransfersAsync(DateTimeOffset? dueBeforeUtc, CancellationToken ct = default);
    Task<IReadOnlyList<AchTransfer>> ListUnreportedSettledAchTransfersAsync(CancellationToken ct = default);

    Task<bool> BatchExistsAsync(string batchNumber, string plaintextSha256, CancellationToken ct = default);
    Task AddInboundBatchAsync(InboundBatchRecord batch, CancellationToken ct = default);
    Task<IReadOnlyList<InboundBatchItem>> ListUnreportedSettledBatchItemsAsync(CancellationToken ct = default);

    Task AddPositivePayIssueAsync(PositivePayAuthorizedIssue issue, CancellationToken ct = default);
    Task<PositivePayAuthorizedIssue?> FindPositivePayIssueBySerialAsync(string serialOrCompanyId, CancellationToken ct = default);
    Task AddPositivePayExceptionAsync(PositivePaySimulatedException exception, CancellationToken ct = default);
    Task<PositivePaySimulatedException?> FindPositivePayExceptionByBankRefAsync(string bankItemReference, CancellationToken ct = default);
    Task<IReadOnlyList<PositivePaySimulatedException>> ListUnreportedPaidPositivePayExceptionsAsync(CancellationToken ct = default);

    Task<Bai2GeneratedStatement?> GetLatestBai2StatementAsync(CancellationToken ct = default);
    Task AddBai2StatementAsync(Bai2GeneratedStatement statement, CancellationToken ct = default);

    Task AddWebhookDeliveryAsync(OutboundWebhookDelivery delivery, CancellationToken ct = default);
    Task<IReadOnlyList<OutboundWebhookDelivery>> ListDueWebhookDeliveriesAsync(DateTimeOffset nowUtc, int maxCount, CancellationToken ct = default);

    Task<SimulationSetting?> GetSimulationSettingAsync(string scopeKey, CancellationToken ct = default);
    Task<IReadOnlyList<SimulationSetting>> ListSimulationSettingsAsync(CancellationToken ct = default);
    Task UpsertSimulationSettingAsync(SimulationSetting setting, CancellationToken ct = default);

    Task<MockBankStateSnapshot> GetStateSnapshotAsync(CancellationToken ct = default);
    Task ResetAllAsync(CancellationToken ct = default);
    Task SaveChangesAsync(CancellationToken ct = default);
}

public sealed record MockBankStateSnapshot(
    int TokenCount,
    int ChargeCount,
    int AchTransferCount,
    int InboundBatchCount,
    int PositivePayIssueCount,
    int PositivePayExceptionCount,
    int Bai2StatementCount,
    int PendingWebhookCount,
    int DeliveredWebhookCount,
    IReadOnlyList<SimulationSetting> Modes);
