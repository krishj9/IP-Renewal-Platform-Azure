using System.Collections.Concurrent;
using System.Text;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;
using Microsoft.Extensions.Options;
using Renci.SshNet;

namespace IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;

public sealed class MockBulkPtoAdapter(
    IMockPtoModeStore modeStore,
    IOptions<SftpOptions> sftpOptions) : IBulkPtoBatchGateway
{
    private readonly SftpOptions _sftp = sftpOptions.Value;
    private readonly ConcurrentDictionary<string, PtoReceiptResult> _receipts = new(StringComparer.Ordinal);

    public PtoChannel Channel => PtoChannel.BULK_CSV;

    public async Task<PtoSubmissionResult> SubmitPaymentAsync(PtoPaymentRequest request, CancellationToken ct = default)
    {
        var results = await SubmitBatchAsync([request], ct);
        return results[0];
    }

    public async Task<IReadOnlyList<PtoSubmissionResult>> SubmitBatchAsync(
        IReadOnlyList<PtoPaymentRequest> requests,
        CancellationToken ct = default)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var batchId = $"USPTO-{DateTimeOffset.UtcNow:yyyyMMddHHmmss}-{Guid.CreateVersion7().ToString("N")[..6].ToUpperInvariant()}";
        var csv = BuildCsv(batchId, requests);
        await UploadCsvToSftpAsync($"{batchId}.csv", csv, ct);

        var mode = modeStore.GetMode(Channel);
        var results = new List<PtoSubmissionResult>(requests.Count);

        if (mode == MockPtoMode.INSUFFICIENT_FUNDS)
        {
            foreach (var req in requests)
            {
                results.Add(new PtoSubmissionResult(
                    req.RenewalOrderId,
                    req.IdempotencyKey,
                    PtoSubmissionOutcome.InsufficientFunds,
                    batchId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "INSUFFICIENT_FUNDS",
                    $"Prefunded USPTO deposit account lacks funds for batch {batchId}."));
            }

            return results;
        }

        // In PARTIAL_FAIL mode, isolate only the final item as failed while all preceding items succeed.
        var failIndex = mode == MockPtoMode.PARTIAL_FAIL ? requests.Count - 1 : -1;

        for (var i = 0; i < requests.Count; i++)
        {
            var req = requests[i];
            if (i == failIndex)
            {
                results.Add(new PtoSubmissionResult(
                    req.RenewalOrderId,
                    req.IdempotencyKey,
                    PtoSubmissionOutcome.Rejected,
                    batchId,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "PARTIAL_BATCH_FAILURE",
                    $"Item {i + 1} of {requests.Count} in bulk batch {batchId} rejected by Mock-Bulk-PTO."));
                continue;
            }

            var externalRef = $"BULK-RCPT-{batchId[^6..]}-{i + 1:00}";
            var fileName = $"bulk-receipt-{req.JurisdictionCode.ToLowerInvariant()}-{req.WindowLabel.ToLowerInvariant()}.pdf";
            var pdfBytes = MockReceiptPdfGenerator.Generate(
                "BULK_CSV",
                externalRef,
                req.RenewalOrderId,
                req.JurisdictionCode,
                req.WindowLabel,
                req.QuotedPtoFee.AmountMinorUnits,
                req.QuotedAgentFee.AmountMinorUnits,
                req.QuotedPtoFee.Currency);

            _receipts[externalRef] = new PtoReceiptResult(externalRef, fileName, pdfBytes);

            results.Add(new PtoSubmissionResult(
                req.RenewalOrderId,
                req.IdempotencyKey,
                PtoSubmissionOutcome.ConfirmedWithReceipt,
                batchId,
                externalRef,
                req.QuotedPtoFee,
                req.QuotedAgentFee,
                pdfBytes,
                fileName,
                null,
                null));
        }

        return results;
    }

    public Task<PtoStatusCheckResult> CheckStatusAsync(string idempotencyKey, CancellationToken ct = default)
    {
        return Task.FromResult(new PtoStatusCheckResult(
            idempotencyKey,
            IsConfirmed: false,
            null,
            null,
            null,
            null,
            null,
            "Bulk CSV batch status is reconciled via SFTP batch receipt files."));
    }

    public Task<PtoReceiptResult?> FetchReceiptAsync(string externalRef, CancellationToken ct = default)
    {
        _receipts.TryGetValue(externalRef, out var receipt);
        return Task.FromResult(receipt);
    }

    private static string BuildCsv(string batchId, IReadOnlyList<PtoPaymentRequest> requests)
    {
        var sb = new StringBuilder();
        sb.AppendLine("batch_id,idempotency_key,tenant_id,renewal_order_id,asset_id,jurisdiction,window_label,pto_fee_minor_units,currency");
        foreach (var req in requests)
        {
            sb.Append(batchId).Append(',')
              .Append(req.IdempotencyKey).Append(',')
              .Append(req.TenantId).Append(',')
              .Append(req.RenewalOrderId).Append(',')
              .Append(req.AssetId).Append(',')
              .Append(req.JurisdictionCode).Append(',')
              .Append(req.WindowLabel).Append(',')
              .Append(req.QuotedPtoFee.AmountMinorUnits).Append(',')
              .AppendLine(req.QuotedPtoFee.Currency);
        }

        return sb.ToString();
    }

    private async Task UploadCsvToSftpAsync(string fileName, string csvContent, CancellationToken ct)
    {
        await Task.Run(() =>
        {
            using var client = new SftpClient(_sftp.Host, _sftp.Port, _sftp.Username, _sftp.Password);
            client.Connect();
            try
            {
                var remoteDir = _sftp.UploadDirectory.TrimEnd('/');
                var remotePath = $"{remoteDir}/{fileName}";
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csvContent));
                client.UploadFile(stream, remotePath, canOverride: true);
            }
            finally
            {
                if (client.IsConnected)
                {
                    client.Disconnect();
                }
            }
        }, ct);
    }
}
