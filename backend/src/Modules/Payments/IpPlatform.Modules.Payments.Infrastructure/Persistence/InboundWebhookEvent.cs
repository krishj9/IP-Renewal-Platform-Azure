namespace IpPlatform.Modules.Payments.Infrastructure.Persistence;

public sealed class InboundWebhookEvent
{
    public Guid Id { get; set; }
    public string Provider { get; set; } = string.Empty;
    public string ProviderEventId { get; set; } = string.Empty;
    public string EventType { get; set; } = string.Empty;
    public string PayloadSha256 { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = string.Empty;
    public DateTimeOffset ReceivedAtUtc { get; set; }
}
