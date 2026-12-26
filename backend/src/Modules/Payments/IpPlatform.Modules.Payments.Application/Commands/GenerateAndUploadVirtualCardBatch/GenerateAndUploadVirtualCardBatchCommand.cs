using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.GenerateAndUploadVirtualCardBatch;

public sealed record GenerateAndUploadVirtualCardBatchCommand(
    IReadOnlyList<Guid>? RenewalOrderIds) : IRequest<DisbursementBatchDto?>;

public sealed class GenerateAndUploadVirtualCardBatchCommandHandler(
    IRequestContext requestContext,
    IRenewalOrderRepository orderRepository,
    IDisbursementBatchRepository batchRepository,
    IBatchFileGenerator<VirtualCardBatchInstruction> vcardGenerator,
    IPgpCryptoService pgpCryptoService,
    IBankSftpTransport sftpTransport,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<GenerateAndUploadVirtualCardBatchCommand, DisbursementBatchDto?>
{
    public async Task<DisbursementBatchDto?> Handle(GenerateAndUploadVirtualCardBatchCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Generating Virtual Card batches requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        var approvedOrders = await ResolveApprovedOrdersAsync(tenantId, request.RenewalOrderIds, ct);
        if (approvedOrders.Count == 0)
        {
            return null;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var fileDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var dailyCount = await batchRepository.CountForDateAsync(tenantId, DisbursementBatchRail.VIRTUAL_CARD, fileDate, ct);
        var modifier = FileIdModifier.ForDailyIndex(dailyCount);
        var batchNumber = $"VCB-{fileDate:yyyyMMdd}-{modifier.Value}-{Guid.CreateVersion7().ToString("N")[^6..].ToUpperInvariant()}";

        var stagedEntries = new List<(Guid?, Guid, string, string, Money)>(approvedOrders.Count);
        var vcInstructions = new List<VirtualCardBatchInstruction>(approvedOrders.Count);

        for (var i = 0; i < approvedOrders.Count; i++)
        {
            var order = approvedOrders[i];
            var key = order.MarkDispatched(nowUtc);
            var trace = $"VCT{fileDate:yyMMdd}{(i + 1):D6}";
            var disbursementAmount = order.QuotedPtoFee + order.QuotedAgentFee;

            stagedEntries.Add((null, order.Id, key.Value, trace, disbursementAmount));
            vcInstructions.Add(new VirtualCardBatchInstruction(
                i + 1,
                order.Id,
                tenantId,
                key.Value,
                $"VEN-{order.JurisdictionCode}-IP-AGENT",
                "8111", // Legal Services MCC
                disbursementAmount,
                fileDate,
                fileDate.AddDays(30),
                order.AssetId.ToString("N")[..12].ToUpperInvariant(),
                order.WindowLabel));
        }

        var batch = DisbursementBatch.Assemble(
            tenantId,
            batchNumber,
            DisbursementBatchRail.VIRTUAL_CARD,
            secCode: null,
            fileDate,
            modifier,
            approvedOrders[0].QuotedPtoFee.Currency,
            stagedEntries,
            nowUtc);

        var generated = vcardGenerator.Generate(batchNumber, modifier.Value, nowUtc, vcInstructions);
        batch.MarkGenerated(generated.PlaintextSha256Hex, generated.ControlHash, generated.ControlTotal.AmountMinorUnits);

        var encrypted = await pgpCryptoService.EncryptAndSignAsync(
            generated.PlaintextFileName,
            generated.PlaintextUtf8Bytes,
            recipientKeyAlias: "bank-vcard-recipient",
            ct);

        await sftpTransport.UploadAtomicWithChecksumAsync("outbound/vcard", encrypted, ct);

        batch.MarkUploaded(
            encrypted.EncryptedFileName,
            encrypted.CiphertextSha256Hex,
            encrypted.RecipientPublicKeyFingerprint,
            DateTimeOffset.UtcNow);

        foreach (var order in approvedOrders)
        {
            order.MarkAwaitingConfirmation($"Issued single-use virtual card in PGP batch {batchNumber}.", DateTimeOffset.UtcNow);
        }

        await batchRepository.AddAsync(batch, ct);
        await unitOfWork.SaveChangesAsync(ct);

        return batch.ToDto();
    }

    private async Task<List<RenewalOrder>> ResolveApprovedOrdersAsync(
        Guid tenantId,
        IReadOnlyList<Guid>? explicitIds,
        CancellationToken ct)
    {
        if (explicitIds is { Count: > 0 })
        {
            var results = new List<RenewalOrder>(explicitIds.Count);
            foreach (var id in explicitIds)
            {
                var order = await orderRepository.GetByIdAsync(id, tenantId, ct);
                if (order is null)
                {
                    throw new DomainException("RENEWAL_ORDER_NOT_FOUND", $"Renewal order '{id}' was not found for this tenant.", 404);
                }

                if (order.Status != RenewalOrderStatus.APPROVED)
                {
                    throw new DomainException(
                        "FINANCE_APPROVAL_REQUIRED",
                        $"Order '{id}' is in status '{order.Status}'; only APPROVED orders may enter a Virtual Card batch.",
                        httpStatusCode: 409);
                }

                results.Add(order);
            }

            return results;
        }

        return (await orderRepository.ListApprovedByChannelAsync(tenantId, PtoChannel.LOCAL_AGENT, ct)).ToList();
    }
}
