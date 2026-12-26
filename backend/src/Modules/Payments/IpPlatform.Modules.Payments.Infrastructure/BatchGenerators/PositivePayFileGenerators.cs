using System.Security.Cryptography;
using System.Text;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;

namespace IpPlatform.Modules.Payments.Infrastructure.BatchGenerators;

public sealed class PositivePayIssueFileGenerator : IBatchFileGenerator<PositivePayIssueInstruction>
{
    public GeneratedBatchFile Generate(
        string batchId,
        char fileIdModifier,
        DateTimeOffset generatedAtUtc,
        IReadOnlyList<PositivePayIssueInstruction> instructions)
    {
        if (instructions.Count == 0)
        {
            throw new DomainException("EMPTY_POSITIVE_PAY_ISSUES", "At least one Positive Pay issue record is required.");
        }

        var currency = instructions[0].AuthorizedAmount.Currency;
        long total = 0;
        var detail = new StringBuilder();

        foreach (var item in instructions)
        {
            total = checked(total + item.AuthorizedAmount.AmountMinorUnits);
            detail.Append("I|")
                .Append(item.InstrumentKind).Append('|')
                .Append(item.BankAccountMasked).Append('|')
                .Append(item.SerialOrCompanyId).Append('|')
                .Append(item.Action).Append('|')
                .Append(item.IssueDate.ToString("yyyy-MM-dd")).Append('|')
                .Append(item.AuthorizedAmount.AmountMinorUnits).Append('|')
                .Append(item.AuthorizedAmount.Currency).Append('|')
                .Append(item.PayeeOrOriginatorName).Append('|')
                .Append(item.ReferenceKey)
                .Append('\n');
        }

        var detailSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(detail.ToString())));
        var full = new StringBuilder();
        full.Append("H|").Append(batchId).Append('|')
            .Append(generatedAtUtc.ToString("yyyyMMdd")).Append('|')
            .Append(generatedAtUtc.ToString("HHmmss")).Append('|')
            .Append(instructions.Count).Append('|')
            .Append(total).Append('\n');
        full.Append(detail);
        full.Append("T|").Append(batchId).Append('|')
            .Append(instructions.Count).Append('|')
            .Append(total).Append('|')
            .Append(detailSha).Append('\n');

        var bytes = Encoding.UTF8.GetBytes(full.ToString());
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var fileName = $"{batchId}.ppay";

        return new GeneratedBatchFile(
            batchId,
            fileName,
            bytes,
            sha,
            instructions.Count,
            Money.FromMinorUnits(total, currency),
            detailSha);
    }
}

public sealed class PositivePayDecisionFileGenerator : IBatchFileGenerator<PositivePayDecisionInstruction>
{
    public GeneratedBatchFile Generate(
        string batchId,
        char fileIdModifier,
        DateTimeOffset generatedAtUtc,
        IReadOnlyList<PositivePayDecisionInstruction> instructions)
    {
        if (instructions.Count == 0)
        {
            throw new DomainException("EMPTY_POSITIVE_PAY_DECISIONS", "At least one Positive Pay decision is required.");
        }

        var currency = instructions[0].PresentedAmount.Currency;
        long total = 0;
        var detail = new StringBuilder();

        foreach (var item in instructions)
        {
            total = checked(total + item.PresentedAmount.AmountMinorUnits);
            detail.Append("DEC|")
                .Append(item.BankItemReference).Append('|')
                .Append(item.InstrumentKind).Append('|')
                .Append(item.PresentedSerialOrCompanyId).Append('|')
                .Append(item.PresentedAmount.AmountMinorUnits).Append('|')
                .Append(item.PresentedAmount.Currency).Append('|')
                .Append(item.Decision).Append('|')
                .Append(item.DecidedByActorId).Append('|')
                .Append(item.Notes.Replace('|', ' '))
                .Append('\n');
        }

        var detailSha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(detail.ToString())));
        var full = new StringBuilder();
        full.Append("H|").Append(batchId).Append('|')
            .Append(generatedAtUtc.ToString("yyyyMMdd")).Append('|')
            .Append(generatedAtUtc.ToString("HHmmss")).Append('|')
            .Append(instructions.Count).Append('|')
            .Append(total).Append('\n');
        full.Append(detail);
        full.Append("T|").Append(batchId).Append('|')
            .Append(instructions.Count).Append('|')
            .Append(total).Append('|')
            .Append(detailSha).Append('\n');

        var bytes = Encoding.UTF8.GetBytes(full.ToString());
        var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var fileName = $"{batchId}.dec";

        return new GeneratedBatchFile(
            batchId,
            fileName,
            bytes,
            sha,
            instructions.Count,
            Money.FromMinorUnits(total, currency),
            detailSha);
    }
}
