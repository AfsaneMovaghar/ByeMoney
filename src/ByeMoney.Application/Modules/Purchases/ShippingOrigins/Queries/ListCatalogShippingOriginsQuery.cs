using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;

public sealed record ListCatalogShippingOriginsQuery(string? RegionCode = null)
    : IRequest<IReadOnlyList<CatalogShippingOriginResponse>>;

public sealed class ListCatalogShippingOriginsQueryHandler(IShippingOriginStore store)
    : IRequestHandler<ListCatalogShippingOriginsQuery, IReadOnlyList<CatalogShippingOriginResponse>>
{
    public async Task<IReadOnlyList<CatalogShippingOriginResponse>> Handle(
        ListCatalogShippingOriginsQuery request,
        CancellationToken ct)
    {
        var regionCode = string.IsNullOrWhiteSpace(request.RegionCode)
            ? null
            : request.RegionCode.Trim();

        if (regionCode is not null && !ShippingSlugRule.IsValid(regionCode))
        {
            return [];
        }

        return await store.GetActiveCatalogOriginsAsync(
            FinancialScope.TarheElahi,
            regionCode,
            ct);
    }
}
