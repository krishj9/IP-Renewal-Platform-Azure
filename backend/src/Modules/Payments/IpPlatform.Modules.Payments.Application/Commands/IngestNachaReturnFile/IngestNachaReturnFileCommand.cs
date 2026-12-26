using System.Text;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.IngestNachaReturnFile;

public sealed record IngestNachaReturnFileCommand : IRequest<BankInboundIngestionResultDto>;

public sealed class IngestNachaReturnFileCommandHandler(
    IRequestContext requestContext,
    IDisbursementBatchRepository batchRepository,
    IRenewalOrderRepository orderRepository,
    IBankSftpTransport sftpTransport,
    IPgpCryptoService pgpCryptoService,
    IExceptionTicketService exceptionTicketService,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<IngestNachaReturnFileCommand, BankInboundIngestionResultDto>
{
    public async Task<BankInboundIngestionResultDto> Handle(IngestNachaReturnFileCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        var files = await sftpTransport.ListInboundFilesAsync("inbound/nacha/returns", ".pgp", ct);
        var filesProcessed = 0;
        var itemsUpdated = 0;
        var exceptionsOpened = 0;
        var notes = new List<string>();

        foreach (var filePath in files)
        {
            var cipherBytes = await sftpTransport.DownloadAndArchiveAsync(filePath, "archive/nacha/returns", ct);
            var plainBytes = await pgpCryptoService.DecryptAndVerifySignatureAsync(cipherBytes, "bank-sender", ct);
            var text = Encoding.UTF8.GetString(plainBytes);
            filesProcessed++;

            foreach (var rawLine in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.TrimEnd('\r');
                // NACHA Return Addenda Record Type '7' + Type Code '99' -> positions 04-06 = Return Code, 07-21 = Original 15-digit Trace Number
                if (!line.StartsWith("799", StringComparison.Ordinal) || line.Length < 21)
                {
                    continue;
                }

                var returnCode = line.Substring(3, 3).Trim();
                var originalTrace = line.Substring(6, 15).Trim();
                var reason = AchReturnReason.Parse(returnCode);

                var batch = await batchRepository.GetByTraceOrIdempotencyKeyAsync(originalTrace, ct);
                if (batch is null || batch.TenantId != tenantId)
                {
                    continue;
                }

                var item = batch.ApplyItemReturn(originalTrace, reason.Code, reason.Description);
                if (item is null)
                {
                    continue;
                }

                // Progress non-returned sibling items in the same batch that were accepted/uploaded to SETTLED.
                foreach (var sibling in batch.Items.Where(x => x.Id != item.Id && x.Status is Domain.Enums.DisbursementBatchItemStatus.UPLOADED or Domain.Enums.DisbursementBatchItemStatus.ACCEPTED))
                {
                    sibling.MarkSettled("Cleared in NACHA settlement window without return.");
                }

                var order = await orderRepository.GetByIdAsync(item.RenewalOrderId, tenantId, ct);
                order?.MarkException($"NACHA {reason.Code} return ({reason.Description}) on trace {originalTrace}.", null, null, DateTimeOffset.UtcNow);

                itemsUpdated++;
                notes.Add($"Isolated return {reason.Code} on trace {originalTrace} (Order {item.RenewalOrderId:N}).");

                var category = reason.Code switch
                {
                    "R29" => "ACH_DEBIT_FILTER_R29",
                    "R02" => "ACH_RETURN_R02",
                    "R01" => "ACH_RETURN_R01",
                    _ => "ACH_RETURN_INVALID_ACCOUNT"
                };

                await exceptionTicketService.CreateAsync(new CreateExceptionTicketRequest(
                    tenantId,
                    item.RenewalOrderId,
                    PtoTransactionId: null,
                    Channel: "NACHA_ACH",
                    Category: category,
                    DueDate: order?.DueDate ?? DateOnly.FromDateTime(DateTime.UtcNow.AddDays(5)),
                    Summary: $"Isolated NACHA {reason.Code} Return ({reason.Description})",
                    Detail: $"Trace {originalTrace} in batch {batch.BatchNumber} returned {reason.Code}. Sibling batch items were not impacted."), ct);
                exceptionsOpened++;
            }
        }

        if (itemsUpdated > 0)
        {
            await unitOfWork.SaveChangesAsync(ct);
        }

        return new BankInboundIngestionResultDto(filesProcessed, itemsUpdated, exceptionsOpened, notes);
    }
}
