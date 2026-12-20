using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;

public sealed record GetAdminShippingRegionQuery(Guid RegionId)
    : IRequest<Result<AdminShippingRegionResponse>>;

public sealed class GetAdminShippingRegionQueryHandler(IShippingOriginStore store)
    : IRequestHandler<GetAdminShippingRegionQuery, Result<AdminShippingRegionResponse>>
{
    public async Task<Result<AdminShippingRegionResponse>> Handle(
        GetAdminShippingRegionQuery request,
        CancellationToken ct)
    {
        if (request.RegionId == Guid.Empty)
        {
            return Result<AdminShippingRegionResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        var sellerId = FinancialScope.TarheElahi;
        var regionId = new ShippingRegionId(request.RegionId);
        var region = await store.GetRegionByIdAsync(regionId, sellerId, ct);
        if (region is null)
        {
            return Result<AdminShippingRegionResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        var countsByRegion = await store.GetOriginCountsByRegionAsync(sellerId, ct);
        var counts = countsByRegion.TryGetValue(region.Id, out var c)
            ? c
            : new RegionOriginCounts(0, 0);

        return Result<AdminShippingRegionResponse>.Success(
            ShippingOriginMapper.ToAdminRegionResponse(region, counts));
    }
}
