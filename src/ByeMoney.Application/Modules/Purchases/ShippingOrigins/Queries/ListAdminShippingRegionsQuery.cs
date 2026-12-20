using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;

public sealed record ListAdminShippingRegionsQuery()
    : IRequest<IReadOnlyList<AdminShippingRegionResponse>>;

public sealed class ListAdminShippingRegionsQueryHandler(IShippingOriginStore store)
    : IRequestHandler<ListAdminShippingRegionsQuery, IReadOnlyList<AdminShippingRegionResponse>>
{
    public async Task<IReadOnlyList<AdminShippingRegionResponse>> Handle(
        ListAdminShippingRegionsQuery request,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        var regions = await store.GetRegionsForSellerAsync(sellerId, ct);
        var countsByRegion = await store.GetOriginCountsByRegionAsync(sellerId, ct);

        return regions
            .Select(region =>
            {
                var counts = countsByRegion.TryGetValue(region.Id, out var c)
                    ? c
                    : new RegionOriginCounts(0, 0);
                return ShippingOriginMapper.ToAdminRegionResponse(region, counts);
            })
            .ToArray();
    }
}
