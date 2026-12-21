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

public sealed class ListAdminShippingOriginsQueryHandler(IShippingOriginStore store)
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

        var responses = new List<AdminShippingOriginResponse>(origins.Count);
        foreach (var origin in origins)
        {
            if (origin.RegionId is null || !regionsById.TryGetValue(origin.RegionId.Value, out var region))
            {
                continue;
            }

            responses.Add(ShippingOriginMapper.ToAdminOriginResponse(
                origin,
                region,
                originIdsWithSettings.Contains(origin.Id)));
        }

        return responses;
    }
}
