using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.IngestBankFunctionalAck;

public sealed record IngestBankFunctionalAckCommand : IRequest<BankInboundIngestionResultDto>;

public sealed class IngestBankFunctionalAckCommandHandler(
    IRequestContext requestContext,
    IDisbursementBatchRepository batchRepository,
    IBankSftpTransport sftpTransport,
    IPgpCryptoService pgpCryptoService,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<IngestBankFunctionalAckCommand, BankInboundIngestionResultDto>
{
    public async Task<BankInboundIngestionResultDto> Handle(IngestBankFunctionalAckCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var files = await sftpTransport.ListInboundFilesAsync("inbound/nacha/ack", ".pgp", ct);
        var filesProcessed = 0;
        var updated = 0;
        var exceptions = 0;
        var notes = new List<string>();

        foreach (var filePath in files)
        {
            var cipherBytes = await sftpTransport.DownloadAndArchiveAsync(filePath, "archive/nacha/ack", ct);
            var plainBytes = await pgpCryptoService.DecryptAndVerifySignatureAsync(cipherBytes, "bank-sender", ct);
            var text = Encoding.UTF8.GetString(plainBytes);
            filesProcessed++;

            foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                // Format: ACK|<batchNumber>|<ACCEPTED|REJECTED_SYNTAX>|<detail>
                var parts = rawLine.Split('|');
                if (parts.Length < 4 || !string.Equals(parts[0], "ACK", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var batchNumber = parts[1].Trim();
                var accepted = string.Equals(parts[2].Trim(), "ACCEPTED", StringComparison.OrdinalIgnoreCase);
                var detail = parts[3].Trim();

                var batch = await batchRepository.GetByBatchNumberAsync(batchNumber, tenantId, ct);
                if (batch is null)
                {
                    continue;
                }

                batch.ApplyFunctionalAck(accepted, detail, DateTimeOffset.UtcNow);
                updated++;
                notes.Add($"Batch {batchNumber}: {(accepted ? "ACCEPTED_BY_BANK" : "REJECTED_SYNTAX")}");

                if (!accepted)
                {
                    var firstOrderId = batch.Items.First().RenewalOrderId;
                    await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                        tenantId,
                        firstOrderId,
                        PtoTransactionId: null,
                        Channel: "NACHA_ACH",
                        Category: "NACHA_SYNTAX_REJECT",
                        DueDate: DateOnly.FromDateTime(DateTime.UtcNow.AddDays(3)),
                        Summary: $"CRITICAL: Bank rejected NACHA batch {batchNumber} syntax",
                        Detail: $"{detail} Do not auto-reupload without correcting batch."), ct);
                    exceptions++;
                }
            }
        }

        if (updated > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        return new BankInboundIngestionResultDto(filesProcessed, updated, exceptions, notes);
    }
}
