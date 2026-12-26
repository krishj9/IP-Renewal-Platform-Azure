using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.TransmitPositivePayIssueBatch;

public sealed record PositivePayIssueInput(
    Guid? RenewalOrderId,
    string InstrumentKind,
    string BankAccountMasked,
    string SerialOrCompanyId,
    string PayeeOrOriginatorName,
    long AuthorizedAmountMinorUnits,
    string Currency);

public sealed record TransmitPositivePayIssueBatchCommand(
    IReadOnlyList<PositivePayIssueInput> Items) : IRequest<PositivePayTransmitResultDto>;

public sealed class TransmitPositivePayIssueBatchCommandHandler(
    IRequestContext requestContext,
    TimeProvider timeProvider,
    IPositivePayIssueRepository issueRepository,
    IBatchFileGenerator<PositivePayIssueInstruction> issueGenerator,
    IPgpCryptoService pgpCryptoService,
    IBankSftpTransport sftpTransport,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<TransmitPositivePayIssueBatchCommand, PositivePayTransmitResultDto>
{
    public async Task<PositivePayTransmitResultDto> Handle(
        TransmitPositivePayIssueBatchCommand request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Transmitting Positive Pay issue files requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        if (request.Items is null || request.Items.Count == 0)
        {
            throw new DomainException("EMPTY_POSITIVE_PAY_BATCH", "At least one Positive Pay issue record is required.");
        }

        var nowUtc = timeProvider.GetUtcNow();
        var issueDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var staged = new List<PositivePayIssueRecord>(request.Items.Count);
        var fileInstructions = new List<PositivePayIssueInstruction>(request.Items.Count);

        foreach (var item in request.Items)
        {
            if (!Enum.TryParse<PositivePayInstrumentKind>(item.InstrumentKind?.Trim(), ignoreCase: true, out var kind))
            {
                throw new DomainException("INVALID_INSTRUMENT_KIND", $"Invalid instrument kind '{item.InstrumentKind}'. Allowed: CHECK, ACH_DEBIT_RULE.", 400);
            }

            var money = Money.FromMinorUnits(item.AuthorizedAmountMinorUnits, item.Currency);
            var rec = PositivePayIssueRecord.Stage(
                tenantId,
                item.RenewalOrderId,
                kind,
                item.BankAccountMasked,
                item.SerialOrCompanyId,
                item.PayeeOrOriginatorName,
                money,
                requestContext.ActorId,
                nowUtc);

            staged.Add(rec);
            fileInstructions.Add(new PositivePayIssueInstruction(
                kind.ToString(),
                rec.BankAccountMasked,
                rec.SerialOrCompanyId,
                kind == PositivePayInstrumentKind.CHECK ? "ISSUED" : "ACTIVE",
                issueDate,
                money,
                rec.PayeeOrOriginatorName,
                rec.Id.ToString("N")));
        }

        var batchId = $"PPAY-ISS-{nowUtc:yyyyMMddHHmmss}-{Guid.CreateVersion7().ToString("N")[^4..].ToUpperInvariant()}";
        var generated = issueGenerator.Generate(batchId, 'A', nowUtc, fileInstructions);
        var encrypted = await pgpCryptoService.EncryptAndSignAsync(
            generated.PlaintextFileName,
            generated.PlaintextUtf8Bytes,
            "bank-positive-pay-recipient",
            ct);

        await sftpTransport.UploadAtomicWithChecksumAsync("outbound/positive-pay/issues", encrypted, ct);

        foreach (var rec in staged)
        {
            rec.MarkTransmitted(encrypted.EncryptedFileName);
            await issueRepository.AddAsync(rec, ct);
        }

        await unitOfWork.SaveChangesAsync(ct);

        return new PositivePayTransmitResultDto(
            encrypted.EncryptedFileName,
            encrypted.CiphertextSha256Hex,
            staged.Count,
            generated.ControlTotal.AmountMinorUnits,
            generated.ControlTotal.Currency,
            staged.Select(r => r.ToDto()).ToList());
    }
}
