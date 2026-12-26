using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Queries.ListRenewalInvoices;
using IpPlatform.Modules.Tenancy.Application.Commands.OnboardTenant;
using IpPlatform.Modules.Tenancy.Application.Dtos;
using IpPlatform.Modules.Tenancy.Application.Queries.GetInvoices;
using MediatR;
using Microsoft.AspNetCore.Mvc;

namespace IpPlatform.Host.Api.Endpoints;

public static class TenancyEndpoints
{
    public static IEndpointRouteBuilder MapTenancyEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1");

        group.MapPost("/tenants", async (
            [FromBody] OnboardTenantRequest request,
            ISender sender,
            CancellationToken ct) =>
        {
            var command = new OnboardTenantCommand(
                request.LegalName,
                request.AdminFullName,
                request.BillingEmail,
                request.CountryCode,
                request.PaymentMethodBrand,
                request.PaymentMethodLast4,
                request.PaymentMethodToken);

            var result = await sender.Send(command, ct);
            return Results.Created($"/api/v1/tenants/{result.TenantId}", result);
        })
        .WithName("OnboardTenant")
        .Produces<OnboardTenantResultDto>(StatusCodes.Status201Created)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden)
        .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/invoices", async (
            [FromQuery(Name = "type")] string? invoiceType,
            ISender sender,
            CancellationToken ct) =>
        {
            var normalizedType = invoiceType?.Trim().ToUpperInvariant();
            if (!string.IsNullOrWhiteSpace(normalizedType) &&
                normalizedType is not ("SOFTWARE" or "RENEWAL"))
            {
                throw new DomainException(
                    "INVALID_INVOICE_TYPE",
                    $"Invalid invoice type '{invoiceType}'. Allowed values: SOFTWARE, RENEWAL.",
                    httpStatusCode: 400);
            }

            var combined = new List<InvoiceDto>();

            if (string.IsNullOrWhiteSpace(normalizedType) || normalizedType == "SOFTWARE")
            {
                var softwareInvoices = await sender.Send(new GetInvoicesQuery("SOFTWARE"), ct);
                combined.AddRange(softwareInvoices);
            }

            if (string.IsNullOrWhiteSpace(normalizedType) || normalizedType == "RENEWAL")
            {
                var renewalInvoices = await sender.Send(new ListRenewalInvoicesQuery(), ct);
                combined.AddRange(renewalInvoices.Select(inv => new InvoiceDto(
                    inv.InvoiceId,
                    inv.TenantId,
                    inv.RenewalOrderId,
                    inv.InvoiceNumber,
                    inv.InvoiceType,
                    inv.Status,
                    inv.TotalAmountMinorUnits,
                    inv.Currency,
                    inv.IssuedAtUtc,
                    inv.DueAtUtc,
                    inv.LineItems.Select(li => new InvoiceLineItemDto(
                        li.LineItemId,
                        li.Category,
                        li.Description,
                        li.Quantity,
                        li.UnitAmountMinorUnits,
                        li.LineTotalMinorUnits,
                        li.Currency)).ToList())));
            }

            var ordered = combined
                .OrderByDescending(i => i.IssuedAtUtc)
                .ToList();

            return Results.Ok(ordered);
        })
        .WithName("GetInvoices")
        .Produces<IReadOnlyList<InvoiceDto>>(StatusCodes.Status200OK)
        .ProducesProblem(StatusCodes.Status400BadRequest)
        .ProducesProblem(StatusCodes.Status403Forbidden);

        return app;
    }
}

public sealed record OnboardTenantRequest(
    string LegalName,
    string AdminFullName,
    string BillingEmail,
    string CountryCode,
    string PaymentMethodBrand,
    string PaymentMethodLast4,
    string PaymentMethodToken);
