using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Aggregates;
using IpPlatform.Modules.Payments.Domain.Enums;
using IpPlatform.Modules.Payments.Domain.ValueObjects;
using MediatR;

namespace IpPlatform.Modules.Payments.Application.Commands.GenerateAndUploadNachaBatch;

public sealed record GenerateAndUploadNachaBatchCommand(
    string? SecCode,
    IReadOnlyList<Guid>? RenewalOrderIds) : IRequest<DisbursementBatchDto?>;

public sealed class GenerateAndUploadNachaBatchCommandHandler(
    IRequestContext requestContext,
    IRenewalOrderRepository orderRepository,
    IDisbursementBatchRepository batchRepository,
    IBatchFileGenerator<NachaEntryInstruction> nachaGenerator,
    IPgpCryptoService pgpCryptoService,
    IBankSftpTransport sftpTransport,
    IPaymentsUnitOfWork unitOfWork) : IRequestHandler<GenerateAndUploadNachaBatchCommand, DisbursementBatchDto?>
{
    public const string DefaultOdfi8 = "02100002";
    public const string DefaultPtoRdfi9 = "071000013";

    public async Task<DisbursementBatchDto?> Handle(GenerateAndUploadNachaBatchCommand request, CancellationToken ct)
    {
        var tenantId = requestContext.TenantId
            ?? throw new DomainException("MISSING_TENANT_ID", "Header 'X-Tenant-Id' is required.", 400);

        if (requestContext.Role is not (Roles.PlatformOps or Roles.FinanceApprover or Roles.System))
        {
            throw new DomainException(
                "FORBIDDEN_ROLE",
                "Generating and transmitting NACHA batches requires PLATFORM_OPS or FINANCE_APPROVER role.",
                httpStatusCode: 403);
        }

        var secCode = AchSecCode.Create(request.SecCode);
        var approvedOrders = await ResolveApprovedOrdersAsync(tenantId, request.RenewalOrderIds, ct);
        if (approvedOrders.Count == 0)
        {
            return null;
        }

        var nowUtc = DateTimeOffset.UtcNow;
        var fileDate = DateOnly.FromDateTime(nowUtc.UtcDateTime);
        var dailyCount = await batchRepository.CountForDateAsync(tenantId, DisbursementBatchRail.NACHA_ACH, fileDate, ct);
        var modifier = FileIdModifier.ForDailyIndex(dailyCount);
        var batchNumber = $"NACH-{fileDate:yyyyMMdd}-{modifier.Value}-{Guid.CreateVersion7().ToString("N")[^6..].ToUpperInvariant()}";

        var stagedEntries = new List<(Guid?, Guid, string, string, Money)>(approvedOrders.Count);
        var nachaInstructions = new List<NachaEntryInstruction>(approvedOrders.Count);

        for (var i = 0; i < approvedOrders.Count; i++)
        {
            var order = approvedOrders[i];
            // Golden Rule #1: strictly enforce APPROVED precondition inside Aggregate!
            var key = order.MarkDispatched(nowUtc);
            var trace = NachaTraceNumber.Create(DefaultOdfi8, i + 1);
            var disbursementAmount = order.QuotedPtoFee + order.QuotedAgentFee;

            stagedEntries.Add((null, order.Id, key.Value, trace.Value, disbursementAmount));

            IReadOnlyList<string> addenda = secCode.Value == "CTX"
                ? [
                    $"RMR*IV*{order.WindowLabel}*{disbursementAmount.AmountMinorUnits}*USD\\",
                    $"REF*IK*{key.Value}*JUR*{order.JurisdictionCode}\\"
                  ]
                : [$"IDEMP*{key.Value}*JUR*{order.JurisdictionCode}*WIN*{order.WindowLabel}\\"];

            nachaInstructions.Add(new NachaEntryInstruction(
                order.Id,
                key.Value,
                DefaultPtoRdfi9,
                "987654321001",
                $"{order.JurisdictionCode} PTO FEE COLLECTION",
                order.WindowLabel,
                disbursementAmount,
                trace.Value,
                secCode.Value,
                addenda));
        }

        var batch = DisbursementBatch.Assemble(
            tenantId,
            batchNumber,
            DisbursementBatchRail.NACHA_ACH,
            secCode.Value,
            fileDate,
            modifier,
            approvedOrders[0].QuotedPtoFee.Currency,
            stagedEntries,
            nowUtc);

        var generated = nachaGenerator.Generate(batchNumber, modifier.Value, nowUtc, nachaInstructions);
        batch.MarkGenerated(generated.PlaintextSha256Hex, generated.ControlHash, generated.ControlTotal.AmountMinorUnits);

        var encrypted = await pgpCryptoService.EncryptAndSignAsync(
            generated.PlaintextFileName,
            generated.PlaintextUtf8Bytes,
            recipientKeyAlias: "bank-nacha-recipient",
            ct);

        await sftpTransport.UploadAtomicWithChecksumAsync("outbound/nacha", encrypted, ct);

        batch.MarkUploaded(
            encrypted.EncryptedFileName,
            encrypted.CiphertextSha256Hex,
            encrypted.RecipientPublicKeyFingerprint,
            DateTimeOffset.UtcNow);

        foreach (var order in approvedOrders)
        {
            // Golden Rule #2: Uploaded to SFTP != Paid; hold in AWAITING_CONFIRMATION.
            order.MarkAwaitingConfirmation($"Uploaded in PGP NACHA batch {batchNumber} ({encrypted.EncryptedFileName}).", DateTimeOffset.UtcNow);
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
                        $"Order '{id}' is in status '{order.Status}'; only APPROVED orders may enter a NACHA batch.",
                        httpStatusCode: 409);
                }

                results.Add(order);
            }

            return results;
        }

        return (await orderRepository.ListApprovedByChannelAsync(tenantId, PtoChannel.BULK_CSV, ct)).ToList();
    }
}
