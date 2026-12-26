using IpPlatform.Modules.Payments.Application.Dtos;
using IpPlatform.Modules.Payments.Domain.Aggregates;

namespace IpPlatform.Modules.Payments.Application;

internal static class PaymentMappings
{
    public static PtoTransactionDto ToDto(this PtoTransaction tx) => new(
        tx.Id,
        tx.RenewalOrderId,
        tx.Channel.ToString(),
        tx.IdempotencyKey.Value,
        tx.AttemptNumber,
        tx.BatchId,
        tx.Status.ToString(),
        tx.ExternalReference,
        tx.ReceiptDocumentId,
        tx.ActualPtoFeeMinorUnits,
        tx.ActualAgentFeeMinorUnits,
        tx.Currency,
        tx.FailureCode,
        tx.FailureDetail,
        tx.SubmittedAtUtc,
        tx.ReconciledAtUtc);

    public static RenewalOrderDto ToDto(
        this RenewalOrder order,
        IReadOnlyList<PtoTransactionDto> transactions) => new(
        order.Id,
        order.TenantId,
        order.DocketEventId,
        order.AssetId,
        order.AssetType,
        order.JurisdictionCode,
        order.WindowLabel,
        order.DueDate,
        order.GraceEndDate,
        order.Channel.ToString(),
        order.QuotedPtoFee.AmountMinorUnits,
        order.QuotedAgentFee.AmountMinorUnits,
        order.QuotedServiceFee.AmountMinorUnits,
        order.QuotedFees.Total.AmountMinorUnits,
        order.QuotedPtoFee.Currency,
        order.ActualPtoFeeMinorUnits,
        order.ActualAgentFeeMinorUnits,
        order.Status.ToString(),
        order.CashReconciliationStatus.ToString(),
        order.AttemptCount,
        order.InstructedByActorId,
        order.InstructedAtUtc,
        order.ApprovedByActorId,
        order.ApprovedAtUtc,
        order.ConfirmedReceiptDocumentId,
        order.ExternalReceiptReference,
        order.ConfirmedAtUtc,
        order.LastExceptionReason,
        order.CreatedAtUtc,
        transactions);

    public static RenewalInvoiceDto ToDto(this RenewalInvoice inv) => new(
        inv.Id,
        inv.TenantId,
        inv.RenewalOrderId,
        inv.InvoiceNumber,
        inv.InvoiceType,
        inv.Status.ToString(),
        inv.TotalAmount.AmountMinorUnits,
        inv.TotalAmount.Currency,
        inv.IssuedAtUtc,
        inv.DueAtUtc,
        inv.LineItems.Select(li => new RenewalInvoiceLineItemDto(
            li.Id,
            li.Category.ToString(),
            li.Description,
            li.Quantity,
            li.UnitAmount.AmountMinorUnits,
            li.LineTotal.AmountMinorUnits,
            li.UnitAmount.Currency)).ToList());
}
