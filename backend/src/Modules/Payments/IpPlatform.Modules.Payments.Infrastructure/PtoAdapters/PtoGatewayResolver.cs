using IpPlatform.BuildingBlocks.Domain;
using IpPlatform.Modules.Payments.Application.Ports;
using IpPlatform.Modules.Payments.Domain.Enums;

namespace IpPlatform.Modules.Payments.Infrastructure.PtoAdapters;

public sealed class PtoGatewayResolver(
    MockApiPtoAdapter apiAdapter,
    MockBulkPtoAdapter bulkAdapter,
    MockAgentPtoAdapter agentAdapter) : IPtoGatewayResolver
{
    public IPtoPaymentGateway Resolve(PtoChannel channel) => channel switch
    {
        PtoChannel.API_REST => apiAdapter,
        PtoChannel.BULK_CSV => bulkAdapter,
        PtoChannel.LOCAL_AGENT => agentAdapter,
        _ => throw new DomainException("UNSUPPORTED_PTO_CHANNEL", $"Unsupported PTO channel '{channel}'.")
    };

    public IBulkPtoBatchGateway ResolveBulk() => bulkAdapter;
}
