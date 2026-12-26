using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using MockBank.Application.Ports;

namespace MockBank.Infrastructure.Webhooks;

public sealed class WebhookSenderOptions
{
    public const string SectionName = "Webhook";

    public string PlatformBaseUrl { get; set; } = "http://localhost:5080";
    public string SigningSecret { get; set; } = "ip-platform-dev-webhook-hmac-secret-v1";
    public bool DeliveryEnabled { get; set; } = true;
}

public sealed class HmacPlatformWebhookClient(
    HttpClient httpClient,
    IOptions<WebhookSenderOptions> options,
    TimeProvider timeProvider) : IPlatformWebhookClient
{
    private readonly WebhookSenderOptions _opts = options.Value;

    public string ComputeSignature(long unixTimestampSeconds, ReadOnlySpan<byte> rawUtf8Body)
    {
        var prefix = Encoding.UTF8.GetBytes($"{unixTimestampSeconds}.");
        var signed = new byte[prefix.Length + rawUtf8Body.Length];
        Buffer.BlockCopy(prefix, 0, signed, 0, prefix.Length);
        rawUtf8Body.CopyTo(signed.AsSpan(prefix.Length));

        var keyBytes = Encoding.UTF8.GetBytes(_opts.SigningSecret);
        var mac = HMACSHA256.HashData(keyBytes, signed);
        return $"v1={Convert.ToHexStringLower(mac)}";
    }

    public async Task<WebhookDispatchResponse> PostSignedWebhookAsync(
        string targetPath,
        string payloadJson,
        CancellationToken ct = default)
    {
        if (!_opts.DeliveryEnabled || string.IsNullOrWhiteSpace(_opts.PlatformBaseUrl))
        {
            return new WebhookDispatchResponse(true, 200, "Delivery disabled in config.");
        }

        try
        {
            var bodyBytes = Encoding.UTF8.GetBytes(payloadJson);
            var ts = timeProvider.GetUtcNow().ToUnixTimeSeconds();
            var sig = ComputeSignature(ts, bodyBytes);

            var baseUri = new Uri(_opts.PlatformBaseUrl.TrimEnd('/') + "/");
            var fullUri = new Uri(baseUri, targetPath.TrimStart('/'));

            using var req = new HttpRequestMessage(HttpMethod.Post, fullUri)
            {
                Content = new ByteArrayContent(bodyBytes)
            };
            req.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            req.Headers.Add("X-Gateway-Timestamp", ts.ToString());
            req.Headers.Add("X-Gateway-Signature", sig);

            using var resp = await httpClient.SendAsync(req, ct);
            if (resp.IsSuccessStatusCode)
            {
                return new WebhookDispatchResponse(true, (int)resp.StatusCode, null);
            }

            var errBody = await resp.Content.ReadAsStringAsync(ct);
            return new WebhookDispatchResponse(false, (int)resp.StatusCode, errBody);
        }
        catch (Exception ex)
        {
            return new WebhookDispatchResponse(false, null, ex.Message);
        }
    }
}
