using System.Collections.Concurrent;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;

public sealed class SftpOptions
{
    public const string SectionName = "Sftp";

    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 2222;
    public string Username { get; set; } = "pto_bulk";
    public string Password { get; set; } = "pto_local_pass";
    public string UploadDirectory { get; set; } = "/upload";
}

public sealed class InMemoryMockPtoModeStore : IMockPtoModeStore
{
    private readonly ConcurrentDictionary<PtoChannel, MockPtoMode> _modes = new(
        new Dictionary<PtoChannel, MockPtoMode>
        {
            [PtoChannel.API_REST] = MockPtoMode.SUCCESS,
            [PtoChannel.BULK_CSV] = MockPtoMode.SUCCESS,
            [PtoChannel.LOCAL_AGENT] = MockPtoMode.SUCCESS
        });

    public MockPtoMode GetMode(PtoChannel channel) =>
        _modes.GetValueOrDefault(channel, MockPtoMode.SUCCESS);

    public void SetMode(PtoChannel channel, MockPtoMode mode) =>
        _modes[channel] = mode;

    public IReadOnlyDictionary<PtoChannel, MockPtoMode> GetAllModes() =>
        new Dictionary<PtoChannel, MockPtoMode>(_modes);
}

public static class MockReceiptPdfGenerator
{
    public static byte[] Generate(
        string channel,
        string externalRef,
        Guid renewalOrderId,
        string jurisdictionCode,
        string windowLabel,
        long ptoFeeMinorUnits,
        long agentFeeMinorUnits,
        string currency)
    {
        var text = $"""
            %PDF-1.4
            % Official Mock PTO Receipt ({channel})
            % ExternalRef: {externalRef}
            % OrderId: {renewalOrderId}
            % Jurisdiction: {jurisdictionCode} Window: {windowLabel}
            % PtoFeeMinorUnits: {ptoFeeMinorUnits} {currency}
            % AgentFeeMinorUnits: {agentFeeMinorUnits} {currency}
            1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj
            2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj
            3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >> endobj
            trailer << /Root 1 0 R >>
            %%EOF
            """;

        return System.Text.Encoding.ASCII.GetBytes(text);
    }
}
