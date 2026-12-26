using System.Security.Cryptography;
using System.Text;
using IpPlatform.Modules.Payments.Application.Ports;
using Microsoft.Extensions.Configuration;

namespace IpPlatform.Modules.Payments.Infrastructure.Security;

/// <summary>
/// Constant-time HMAC-SHA256 webhook signature verifier with a strict 300-second replay window.
/// Header convention: X-Gateway-Timestamp (Unix epoch seconds) + X-Gateway-Signature ("v1=<64-hex>").
/// </summary>
public sealed class HmacSha256WebhookVerifier(IConfiguration configuration) : IWebhookSignatureVerifier
{
    public const long MaxReplayWindowSeconds = 300;
    public const string DefaultDevSigningSecret = "ip-platform-dev-webhook-hmac-secret-v1";

    public bool VerifyHmacSha256(
        string provider,
        long unixTimestampSeconds,
        ReadOnlySpan<byte> rawPayloadUtf8,
        string signatureHeaderValue,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(provider) || string.IsNullOrWhiteSpace(signatureHeaderValue))
        {
            return false;
        }

        // Strict +/- 300s replay-attack protection.
        var deltaSeconds = Math.Abs(nowUtc.ToUnixTimeSeconds() - unixTimestampSeconds);
        if (deltaSeconds > MaxReplayWindowSeconds)
        {
            return false;
        }

        var expectedBytes = ComputeMacBytes(ResolveSecret(provider), unixTimestampSeconds, rawPayloadUtf8);

        // Support comma-separated signatures (e.g. "v1=...,v1=...") for seamless key rotation.
        foreach (var part in signatureHeaderValue.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var hex = part.StartsWith("v1=", StringComparison.OrdinalIgnoreCase)
                ? part[3..]
                : part;

            if (hex.Length != 64)
            {
                continue;
            }

            try
            {
                var providedBytes = Convert.FromHexString(hex);
                if (providedBytes.Length == expectedBytes.Length &&
                    CryptographicOperations.FixedTimeEquals(expectedBytes, providedBytes))
                {
                    return true;
                }
            }
            catch (FormatException)
            {
                // Ignore malformed hex candidate.
            }
        }

        return false;
    }

    public string ComputeTestSignature(string provider, long unixTimestampSeconds, ReadOnlySpan<byte> rawPayloadUtf8)
    {
        var mac = ComputeMacBytes(ResolveSecret(provider), unixTimestampSeconds, rawPayloadUtf8);
        return $"v1={Convert.ToHexStringLower(mac)}";
    }

    private string ResolveSecret(string provider)
    {
        var normalized = provider.Trim().ToLowerInvariant();
        var configured = configuration[$"PaymentWebhooks:Secrets:{normalized}"]
            ?? configuration["PaymentWebhooks:DefaultSecret"];

        return string.IsNullOrWhiteSpace(configured) ? DefaultDevSigningSecret : configured;
    }

    private static byte[] ComputeMacBytes(string secret, long unixTimestampSeconds, ReadOnlySpan<byte> rawPayloadUtf8)
    {
        var prefix = Encoding.UTF8.GetBytes($"{unixTimestampSeconds}.");
        var signedContent = new byte[prefix.Length + rawPayloadUtf8.Length];
        Buffer.BlockCopy(prefix, 0, signedContent, 0, prefix.Length);
        rawPayloadUtf8.CopyTo(signedContent.AsSpan(prefix.Length));

        var keyBytes = Encoding.UTF8.GetBytes(secret);
        return HMACSHA256.HashData(keyBytes, signedContent);
    }
}
