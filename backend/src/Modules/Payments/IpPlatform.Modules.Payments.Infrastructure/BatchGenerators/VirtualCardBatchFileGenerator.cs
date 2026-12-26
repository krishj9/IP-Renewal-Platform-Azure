using System.Security.Cryptography;
using System.Text;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;

namespace IpPlatform.Modules.Payments.Infrastructure.BatchGenerators;

/// <summary>
/// Pipe-delimited H/D/T Commercial Single-Use Virtual Card batch settlement file generator
/// using strictly integer minor units and detached detail SHA-256 checksums.
/// </summary>
public sealed class VirtualCardBatchFileGenerator : IBatchFileGenerator<VirtualCardBatchInstruction>
{
    public GeneratedBatchFile Generate(
        string batchId,
        char fileIdModifier,
        DateTimeOffset generatedAtUtc,
        IReadOnlyList<VirtualCardBatchInstruction> instructions)
    {
        if (instructions.Count == 0)
        {
            throw new DomainException("EMPTY_VCARD_BATCH", "At least one Virtual Card instruction is required.");
        }

        var currency = instructions[0].ExactCapAmount.Currency;
        long totalMinorUnits = 0;
        var detailBuilder = new StringBuilder();

        foreach (var item in instructions)
        {
            totalMinorUnits = checked(totalMinorUnits + item.ExactCapAmount.AmountMinorUnits);
            detailBuilder
                .Append("D|")
                .Append(item.SequenceNumber).Append('|')
                .Append(item.IdempotencyKey).Append('|')
                .Append(item.TenantId).Append('|')
                .Append(item.PayeeVendorId).Append('|')
                .Append(item.AllowedMcc).Append('|')
                .Append(item.ExactCapAmount.AmountMinorUnits).Append('|')
                .Append(item.ExactCapAmount.Currency).Append('|')
                .Append(item.ValidFrom.ToString("yyyy-MM-dd")).Append('|')
                .Append(item.ValidUntil.ToString("yyyy-MM-dd")).Append('|')
                .Append("EXACT_MATCH|")
                .Append(item.OfficialNumberOrRef).Append('|')
                .Append(item.WindowLabel)
                .Append('\n');
        }

        var detailContent = detailBuilder.ToString();
        var detailSha256 = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(detailContent)));

        var full = new StringBuilder();
        full.Append("H|")
            .Append(batchId).Append('|')
            .Append(generatedAtUtc.ToString("yyyyMMdd")).Append('|')
            .Append(generatedAtUtc.ToString("HHmmss")).Append('|')
            .Append("IP_PLATFORM_TREASURY|")
            .Append(currency).Append('|')
            .Append(instructions.Count).Append('|')
            .Append(totalMinorUnits)
            .Append('\n');
        full.Append(detailContent);
        full.Append("T|")
            .Append(batchId).Append('|')
            .Append(instructions.Count).Append('|')
            .Append(totalMinorUnits).Append('|')
            .Append(detailSha256)
            .Append('\n');

        var bytes = Encoding.UTF8.GetBytes(full.ToString());
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var cleanId = new string(batchId.Where(char.IsLetterOrDigit).ToArray());
        var fileName = $"VCARD_ISSUANCE_{generatedAtUtc:yyyyMMdd}_{generatedAtUtc:HHmmss}_{fileIdModifier}_{cleanId[^Math.Min(8, cleanId.Length)..]}.psv";

        return new GeneratedBatchFile(
            batchId,
            fileName,
            bytes,
            sha256,
            instructions.Count,
            Money.FromMinorUnits(totalMinorUnits, currency),
            detailSha256);
    }
}
