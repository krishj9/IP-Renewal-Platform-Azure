using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.IngestPositivePayExceptions;

public sealed record IngestPositivePayExceptionsCommand : IRequest<IReadOnlyList<PositivePayExceptionDto>>;

public sealed class IngestPositivePayExceptionsCommandHandler(
    IRequestContext requestContext,
    TimeProvider timeProvider,
    IPositivePayIssueRepository issueRepository,
    IPositivePayExceptionRepository exceptionRepository,
    IBankSftpTransport sftpTransport,
    IPgpCryptoService pgpCryptoService,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<IngestPositivePayExceptionsCommand, IReadOnlyList<PositivePayExceptionDto>>
{
    public async Task<IReadOnlyList<PositivePayExceptionDto>> Handle(
        IngestPositivePayExceptionsCommand request,
        CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var files = await sftpTransport.ListInboundFilesAsync("inbound/positive-pay/exceptions", ".pgp", ct);
        var nowUtc = timeProvider.GetUtcNow();
        var ingested = new List<PositivePayException>();

        foreach (var filePath in files)
        {
            var cipher = await sftpTransport.DownloadAndArchiveAsync(filePath, "archive/positive-pay/exceptions", ct);
            var plain = await pgpCryptoService.DecryptAndVerifySignatureAsync(cipher, "bank-sender", ct);
            var text = Encoding.UTF8.GetString(plain);

            foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // Format: E|<bankRef>|<CHECK|ACH_DEBIT_RULE>|<serialOrCompanyId>|<presentedPayee>|<amountMinor>|<currency>|<mismatchReason>|<cutoffIsoUtc>
                var parts = rawLine.Split('|');
                if (parts.Length < 9 || !string.Equals(parts[0], "E", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var bankRef = parts[1].Trim();
                if (await exceptionRepository.ExistsByBankReferenceAsync(tenantId, bankRef, ct))
                {
                    continue;
                }

                if (!Enum.TryParse<PositivePayInstrumentKind>(parts[2].Trim(), ignoreCase: true, out var kind))
                {
                    continue;
                }

                var serial = parts[3].Trim();
                var presentedPayee = parts[4].Trim();
                var presentedAmount = Money.FromMinorUnits(long.Parse(parts[5].Trim()), parts[6].Trim());
                var mismatchReason = parts[7].Trim();
                var cutoffAtUtc = DateTimeOffset.Parse(parts[8].Trim());

                var matchingIssue = await issueRepository.GetBySerialAsync(tenantId, serial, ct);
                var exRecord = PositivePayException.Ingest(
                    tenantId,
                    matchingIssue?.Id,
                    exceptionTicketId: null,
                    bankRef,
                    kind,
                    serial,
                    presentedPayee,
                    presentedAmount,
                    matchingIssue?.PayeeOrOriginatorName,
                    matchingIssue?.AuthorizedAmount.AmountMinorUnits,
                    matchingIssue?.CreatedByActorId,
                    mismatchReason,
                    BankCutoffWindow.Create(cutoffAtUtc),
                    nowUtc);

                var ticket = await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    tenantId,
                    matchingIssue?.RenewalOrderId ?? exRecord.Id,
                    PtoTransactionId: null,
                    Channel: "POSITIVE_PAY",
                    Category: "POSITIVE_PAY_EXCEPTION",
                    DueDate: DateOnly.FromDateTime(cutoffAtUtc.UtcDateTime),
                    Summary: $"CRITICAL Positive Pay Exception ({mismatchReason}): {presentedPayee}",
                    Detail: $"Bank item {bankRef} presented {presentedAmount} for '{serial}'. Cutoff: {cutoffAtUtc:O} (auto-RETURN at T-15m)."), ct);

                exRecord.AttachTicket(ticket.Id);
                await exceptionRepository.AddAsync(exRecord, ct);
                ingested.Add(exRecord);
            }
        }

        if (ingested.Count > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        return ingested.Select(e => e.ToDto()).ToList();
    }
}
