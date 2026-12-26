using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.IngestVirtualCardSettlementFile;

public sealed record IngestVirtualCardSettlementFileCommand : IRequest<BankInboundIngestionResultDto>;

public sealed class IngestVirtualCardSettlementFileCommandHandler(
    IRequestContext requestContext,
    IDisbursementBatchRepository batchRepository,
    IBankSftpTransport sftpTransport,
    IPgpCryptoService pgpCryptoService,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<IngestVirtualCardSettlementFileCommand, BankInboundIngestionResultDto>
{
    public async Task<BankInboundIngestionResultDto> Handle(IngestVirtualCardSettlementFileCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var files = await sftpTransport.ListInboundFilesAsync("inbound/vcard/settlement", ".pgp", ct);
        var filesProcessed = 0;
        var itemsUpdated = 0;
        var exceptionsOpened = 0;
        var notes = new List<string>();

        foreach (var filePath in files)
        {
            var cipherBytes = await sftpTransport.DownloadAndArchiveAsync(filePath, "archive/vcard/settlement", ct);
            var plainBytes = await pgpCryptoService.DecryptAndVerifySignatureAsync(cipherBytes, "bank-sender", ct);
            var text = Encoding.UTF8.GetString(plainBytes);
            filesProcessed++;

            foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // Format: S|<idempotencyKey>|<CLEARED|VARIANCE|EXPIRED>|<settledMinorUnits>|<detail>
                var parts = rawLine.Split('|');
                if (parts.Length < 5 || !string.Equals(parts[0], "S", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var key = parts[1].Trim();
                var outcome = parts[2].Trim().ToUpperInvariant();
                var settledMinor = long.TryParse(parts[3].Trim(), out var amt) ? amt : 0L;
                var detail = parts[4].Trim();

                var batch = await batchRepository.GetByTraceOrIdempotencyKeyAsync(key, ct);
                if (batch is null || batch.TenantId != tenantId)
                {
                    continue;
                }

                if (outcome == "CLEARED")
                {
                    var item = batch.ApplyItemSettled(key, detail);
                    if (item is not null)
                    {
                        itemsUpdated++;
                        notes.Add($"Virtual Card {key} CLEARED ({settledMinor} minor units).");
                    }
                }
                else
                {
                    var item = batch.ApplyItemReturn(key, outcome, detail);
                    if (item is not null)
                    {
                        itemsUpdated++;
                        exceptionsOpened++;
                        notes.Add($"Virtual Card {key} flagged {outcome} ({settledMinor} minor units).");

                        await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                            tenantId,
                            item.RenewalOrderId,
                            PtoTransactionId: null,
                            Channel: "VIRTUAL_CARD",
                            Category: "VIRTUAL_CARD_SETTLEMENT_VARIANCE",
                            DueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
                            Summary: $"Virtual Card settlement {outcome} on batch {batch.BatchNumber}",
                            Detail: $"{detail} (expected {item.Amount.AmountMinorUnits}, reported {settledMinor})."), ct);
                    }
                }
            }
        }

        if (itemsUpdated > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        return new BankInboundIngestionResultDto(filesProcessed, itemsUpdated, exceptionsOpened, notes);
    }
}
