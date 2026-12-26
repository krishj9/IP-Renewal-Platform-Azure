using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Tenancy.Application.Ports;
using MediatR;

namespace IpPlatform.Modules.Tenancy.Application.Commands.MarkSoftwareInvoicePaid;

public sealed record MarkSoftwareInvoicePaidCommand(
    Guid TenantId,
    Guid InvoiceId,
    DateTimeOffset PaidAtUtc) : IRequest<bool>;

public sealed class MarkSoftwareInvoicePaidCommandHandler(
    ISoftwareInvoiceRepository invoiceRepository,
    ITenancyUnitOfWork unitOfWork) : IRequestHandler<MarkSoftwareInvoicePaidCommand, bool>
{
    public async Task<bool> Handle(MarkSoftwareInvoicePaidCommand request, CancellationToken ct)
    {
        var invoice = await invoiceRepository.GetByIdAsync(request.InvoiceId, request.TenantId, ct);
        if (invoice is null)
        {
            return false;
        }

        invoice.MarkPaid(request.PaidAtUtc);
        await unitOfWork.SaveChangesAsync(ct);
        return true;
    }
}
