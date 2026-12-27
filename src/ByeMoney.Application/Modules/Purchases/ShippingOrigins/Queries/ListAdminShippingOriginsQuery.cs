using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;

public sealed record ListAdminShippingOriginsQuery(
    Guid? RegionId = null,
    bool? IsActive = null)
    : IRequest<IReadOnlyList<AdminShippingOriginResponse>>;

public sealed class ListAdminShippingOriginsQueryHandler(
    IShippingOriginStore store,
    IGeographyStore geographyStore)
    : IRequestHandler<ListAdminShippingOriginsQuery, IReadOnlyList<AdminShippingOriginResponse>>
{
    public async Task<IReadOnlyList<AdminShippingOriginResponse>> Handle(
        ListAdminShippingOriginsQuery request,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        ShippingRegionId? regionFilter = request.RegionId.HasValue
            ? new ShippingRegionId(request.RegionId.Value)
            : null;

        var regions = await store.GetRegionsForSellerAsync(sellerId, ct);
        var regionsById = regions.ToDictionary(r => r.Id);
        var origins = await store.GetOriginsForSellerAsync(sellerId, regionFilter, request.IsActive, ct);
        var originIdsWithSettings = await store.GetOriginIdsWithSettingsAsync(
            origins.Select(o => o.Id).ToArray(),
            ct);
        var (citiesById, provincesById) = await ShippingOriginGeographyResolver.LoadForOriginsAsync(
            geographyStore,
            origins,
            ct);

        var responses = new List<AdminShippingOriginResponse>(origins.Count);
        foreach (var origin in origins)
        {
            if (origin.RegionId is null || !regionsById.TryGetValue(origin.RegionId.Value, out var region))
            {
                continue;
            }

            var city = origin.SenderProfile?.InternalCityId is { } cityId && citiesById.TryGetValue(cityId, out var c)
                ? c
                : null;
            var province = city is not null && provincesById.TryGetValue(city.ProvinceId, out var p)
                ? p
                : null;

            responses.Add(ShippingOriginMapper.ToAdminOriginResponse(
                origin,
                region,
                originIdsWithSettings.Contains(origin.Id),
                city,
                province));
        }

        return responses;
    }
}
