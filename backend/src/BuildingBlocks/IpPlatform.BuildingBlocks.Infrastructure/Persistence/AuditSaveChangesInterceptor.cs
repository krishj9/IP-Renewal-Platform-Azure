using System.Runtime.CompilerServices;
using System.Text.Json;
using IpPlatform.BuildingBlocks.Application.Abstractions;
using IpPlatform.BuildingBlocks.Application.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace IpPlatform.BuildingBlocks.Infrastructure.Persistence;

/// <summary>
/// Captures insert-only before/after JSON snapshots for tracked entities and writes
/// them into ops.audit_entries using the active database connection and transaction.
/// </summary>
public sealed class AuditSaveChangesInterceptor(
    IRequestContext requestContext,
    IAuditEntryWriter auditEntryWriter) : SaveChangesInterceptor
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly ConditionalWeakTable<DbContext, List<AuditWriteRequest>> _pending = new();

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null)
        {
            CapturePendingEntries(eventData.Context);
        }

        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null &&
            _pending.TryGetValue(eventData.Context, out var entries) &&
            entries.Count > 0)
        {
            _pending.Remove(eventData.Context);

            var connection = eventData.Context.Database.GetDbConnection();
            var transaction = eventData.Context.Database.CurrentTransaction?.GetDbTransaction();

            await auditEntryWriter.WriteAsync(connection, transaction, entries, cancellationToken);
        }

        return await base.SavedChangesAsync(eventData, result, cancellationToken);
    }

    public override Task SaveChangesFailedAsync(
        DbContextErrorEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (eventData.Context is not null)
        {
            _pending.Remove(eventData.Context);
        }

        return base.SaveChangesFailedAsync(eventData, cancellationToken);
    }

    private void CapturePendingEntries(DbContext context)
    {
        var entries = new List<AuditWriteRequest>();
        var nowUtc = DateTimeOffset.UtcNow;

        foreach (var entry in context.ChangeTracker.Entries())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            if (entry.Entity is OutboxMessage)
            {
                continue;
            }

            if (entry.Metadata.IsOwned())
            {
                continue;
            }

            var entityTypeName = entry.Metadata.ClrType.Name;
            if (entityTypeName is "AuditEntry" or "InboundWebhookEvent")
            {
                continue;
            }

            var tenantId = ResolveTenantId(entry);
            if (tenantId == Guid.Empty)
            {
                continue;
            }

            var entityId = ResolveEntityId(entry);
            var (beforeJson, afterJson) = BuildSnapshots(entry);
            var action = ResolveAction(entry, entityTypeName);

            entries.Add(new AuditWriteRequest(
                Id: Guid.CreateVersion7(),
                TenantId: tenantId,
                ActorId: string.IsNullOrWhiteSpace(requestContext.ActorId) ? "system" : requestContext.ActorId,
                ActorRole: string.IsNullOrWhiteSpace(requestContext.Role) ? "SYSTEM" : requestContext.Role,
                Action: action,
                EntityType: entityTypeName,
                EntityId: entityId,
                BeforeJson: beforeJson,
                AfterJson: afterJson,
                Reason: null,
                CorrelationId: string.IsNullOrWhiteSpace(requestContext.CorrelationId)
                    ? Guid.CreateVersion7().ToString("N")
                    : requestContext.CorrelationId,
                OccurredAtUtc: nowUtc));
        }

        if (entries.Count > 0)
        {
            _pending.AddOrUpdate(context, entries);
        }
    }

    private Guid ResolveTenantId(EntityEntry entry)
    {
        var tenantIdProp = entry.Metadata.FindProperty("TenantId");
        if (tenantIdProp is not null && entry.Property("TenantId").CurrentValue is Guid tenantId && tenantId != Guid.Empty)
        {
            return tenantId;
        }

        if (string.Equals(entry.Metadata.ClrType.Name, "Tenant", StringComparison.Ordinal) &&
            entry.Property("Id").CurrentValue is Guid selfId &&
            selfId != Guid.Empty)
        {
            return selfId;
        }

        return requestContext.TenantId ?? Guid.Empty;
    }

    private static string ResolveEntityId(EntityEntry entry)
    {
        var idProp = entry.Metadata.FindProperty("Id");
        if (idProp is not null && entry.Property("Id").CurrentValue is not null)
        {
            return entry.Property("Id").CurrentValue!.ToString() ?? string.Empty;
        }

        return string.Empty;
    }

    private static string ResolveAction(EntityEntry entry, string entityType)
    {
        if (string.Equals(entityType, "DocketEvent", StringComparison.Ordinal) &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("VerificationStatus") is not null)
        {
            var statusProp = entry.Property("VerificationStatus");
            if (statusProp.IsModified &&
                string.Equals(statusProp.CurrentValue?.ToString(), "VERIFIED", StringComparison.Ordinal))
            {
                return "DOCKET_EVENT_VERIFIED";
            }
        }

        if (string.Equals(entityType, "RenewalOrder", StringComparison.Ordinal) &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("Status") is not null)
        {
            var statusProp = entry.Property("Status");
            if (statusProp.IsModified)
            {
                return statusProp.CurrentValue?.ToString() switch
                {
                    "INSTRUCTED_PAY" => "RENEWAL_INSTRUCTED_PAY",
                    "INSTRUCTED_LAPSE" => "RENEWAL_INSTRUCTED_LAPSE",
                    "APPROVED" => "RENEWAL_APPROVED",
                    "DISPATCHED" => "RENEWAL_DISPATCHED",
                    "AWAITING_CONFIRMATION" => "RENEWAL_AWAITING_CONFIRMATION",
                    "CONFIRMED_PAID" => "RENEWAL_CONFIRMED_PAID",
                    "EXCEPTION" => "RENEWAL_EXCEPTION_RAISED",
                    _ => "RENEWAL_ORDER_UPDATED"
                };
            }
        }

        if (string.Equals(entityType, "ExceptionTicket", StringComparison.Ordinal) &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("Status") is not null)
        {
            var statusProp = entry.Property("Status");
            if (statusProp.IsModified &&
                string.Equals(statusProp.CurrentValue?.ToString(), "RESOLVED", StringComparison.Ordinal))
            {
                return "EXCEPTION_TICKET_RESOLVED";
            }
        }

        if (string.Equals(entityType, "TenantPaymentInstrument", StringComparison.Ordinal) &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("VerificationStatus") is not null)
        {
            var statusProp = entry.Property("VerificationStatus");
            if (statusProp.IsModified)
            {
                return statusProp.CurrentValue?.ToString() switch
                {
                    "VERIFIED" => "PAYMENT_INSTRUMENT_VERIFIED",
                    "VERIFICATION_LOCKED" => "PAYMENT_INSTRUMENT_LOCKED",
                    "DEBIT_FILTER_BLOCKED" => "PAYMENT_INSTRUMENT_DEBIT_FILTER_BLOCKED",
                    "INVALIDATED" => "PAYMENT_INSTRUMENT_INVALIDATED",
                    _ => "PAYMENT_INSTRUMENT_UPDATED"
                };
            }
        }

        if (string.Equals(entityType, "PaymentInstruction", StringComparison.Ordinal) &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("Status") is not null)
        {
            var statusProp = entry.Property("Status");
            if (statusProp.IsModified)
            {
                return statusProp.CurrentValue?.ToString() switch
                {
                    "AUTHORIZED" => "PAYMENT_CARD_AUTHORIZED",
                    "CAPTURED" => "PAYMENT_CARD_CAPTURED",
                    "DISPUTED" => "PAYMENT_CARD_DISPUTED",
                    "ACCEPTED_BY_ODFI" => "PAYMENT_ACH_ACCEPTED_BY_ODFI",
                    "SETTLED_PROVISIONAL" => "PAYMENT_ACH_SETTLED_PROVISIONAL",
                    "FINALIZED" => "PAYMENT_ACH_FINALIZED",
                    "RETURNED" => "PAYMENT_ACH_RETURNED",
                    "DECLINED" => "PAYMENT_RAIL_DECLINED",
                    "AWAITING_GATEWAY_CONFIRMATION" => "PAYMENT_RAIL_AWAITING_CONFIRMATION",
                    _ => "PAYMENT_INSTRUCTION_UPDATED"
                };
            }
        }

        if (string.Equals(entityType, "PositivePayException", StringComparison.Ordinal) &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("Status") is not null)
        {
            var statusProp = entry.Property("Status");
            if (statusProp.IsModified)
            {
                return statusProp.CurrentValue?.ToString() switch
                {
                    "DECIDED_PAY" => "POSITIVE_PAY_DECIDED_PAY",
                    "DECIDED_RETURN" => "POSITIVE_PAY_DECIDED_RETURN",
                    "AUTO_RETURNED_AT_CUTOFF" => "POSITIVE_PAY_AUTO_RETURNED",
                    _ => "POSITIVE_PAY_EXCEPTION_UPDATED"
                };
            }
        }

        if (entityType is "SoftwareInvoice" or "RenewalInvoice" &&
            entry.State == EntityState.Modified &&
            entry.Metadata.FindProperty("Status") is not null)
        {
            var statusProp = entry.Property("Status");
            if (statusProp.IsModified &&
                string.Equals(statusProp.CurrentValue?.ToString(), "PAID", StringComparison.Ordinal))
            {
                return entityType == "SoftwareInvoice" ? "SOFTWARE_INVOICE_PAID" : "RENEWAL_INVOICE_PAID";
            }
        }

        return (entityType, entry.State) switch
        {
            ("Tenant", EntityState.Added) => "TENANT_ONBOARDED",
            ("Subscription", EntityState.Added) => "SUBSCRIPTION_ACTIVATED",
            ("SoftwareInvoice", EntityState.Added) => "SOFTWARE_INVOICE_ISSUED",
            ("IpAsset", EntityState.Added) => "IP_ASSET_CREATED",
            ("DocketEvent", EntityState.Added) => "DOCKET_EVENT_CREATED",
            ("DocumentAttachment", EntityState.Added) => "DOCUMENT_ATTACHED",
            ("RenewalOrder", EntityState.Added) => "RENEWAL_ORDER_CREATED",
            ("PtoTransaction", EntityState.Added) => "PTO_TRANSACTION_CREATED",
            ("RenewalInvoice", EntityState.Added) => "RENEWAL_INVOICE_ISSUED",
            ("TenantPaymentInstrument", EntityState.Added) => "PAYMENT_INSTRUMENT_REGISTERED",
            ("PaymentInstruction", EntityState.Added) => "PAYMENT_INSTRUCTION_CREATED",
            ("PaymentRailAttempt", EntityState.Added) => "PAYMENT_RAIL_ATTEMPT_RECORDED",
            ("DisbursementBatch", EntityState.Added) => "DISBURSEMENT_BATCH_UPLOADED",
            ("DisbursementBatchItem", EntityState.Added) => "DISBURSEMENT_BATCH_ITEM_STAGED",
            ("CashReconciliationMatch", EntityState.Added) => "CASH_RECONCILED_3WAY",
            ("SuspenseLedgerEntry", EntityState.Added) => "SUSPENSE_ENTRY_CREATED",
            ("ExceptionTicket", EntityState.Added) => "EXCEPTION_TICKET_CREATED",
            (_, EntityState.Added) => $"{ToUpperSnake(entityType)}_CREATED",
            (_, EntityState.Modified) => $"{ToUpperSnake(entityType)}_UPDATED",
            (_, EntityState.Deleted) => $"{ToUpperSnake(entityType)}_DELETED",
            _ => "ENTITY_CHANGED"
        };
    }

    private static (string? BeforeJson, string AfterJson) BuildSnapshots(EntityEntry entry)
    {
        if (entry.State == EntityState.Added)
        {
            return (null, SerializeState(entry, useOriginal: false));
        }

        if (entry.State == EntityState.Deleted)
        {
            return (SerializeState(entry, useOriginal: true), JsonSerializer.Serialize(new { deleted = true }, JsonOptions));
        }

        return (
            SerializeState(entry, useOriginal: true),
            SerializeState(entry, useOriginal: false));
    }

    private static string SerializeState(EntityEntry entry, bool useOriginal)
    {
        var data = new Dictionary<string, object?>(StringComparer.Ordinal);

        foreach (var prop in entry.Properties)
        {
            if (prop.Metadata.IsShadowProperty())
            {
                continue;
            }

            data[prop.Metadata.Name] = useOriginal ? prop.OriginalValue : prop.CurrentValue;
        }

        foreach (var complex in entry.ComplexProperties)
        {
            var complexData = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var complexProp in complex.Properties)
            {
                if (!complexProp.Metadata.IsShadowProperty())
                {
                    complexData[complexProp.Metadata.Name] = useOriginal ? complexProp.OriginalValue : complexProp.CurrentValue;
                }
            }

            data[complex.Metadata.Name] = complexData;
        }

        foreach (var reference in entry.References)
        {
            if (reference.TargetEntry is { } target && target.Metadata.IsOwned())
            {
                var ownedData = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var ownedProp in target.Properties)
                {
                    if (!ownedProp.Metadata.IsShadowProperty())
                    {
                        ownedData[ownedProp.Metadata.Name] = useOriginal ? ownedProp.OriginalValue : ownedProp.CurrentValue;
                    }
                }

                data[reference.Metadata.Name] = ownedData;
            }
        }

        return JsonSerializer.Serialize(data, JsonOptions);
    }

    private static string ToUpperSnake(string value)
    {
        var chars = new List<char>(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (i > 0 && char.IsUpper(c) && !char.IsUpper(value[i - 1]))
            {
                chars.Add('_');
            }

            chars.Add(char.ToUpperInvariant(c));
        }

        return new string(chars.ToArray());
    }
}
