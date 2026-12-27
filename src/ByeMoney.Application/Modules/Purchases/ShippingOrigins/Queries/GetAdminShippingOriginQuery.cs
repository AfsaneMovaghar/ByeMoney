using ByeMoney.Application.Modules.Geography.Interfaces;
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

public sealed record GetAdminShippingOriginQuery(string OriginId)
    : IRequest<Result<AdminShippingOriginResponse>>;

public sealed class GetAdminShippingOriginQueryHandler(
    IShippingOriginStore store,
    IGeographyStore geographyStore)
    : IRequestHandler<GetAdminShippingOriginQuery, Result<AdminShippingOriginResponse>>
{
    public async Task<Result<AdminShippingOriginResponse>> Handle(
        GetAdminShippingOriginQuery request,
        CancellationToken ct)
    {
        var normalizedOriginId = request.OriginId?.Trim();
        if (!ShippingSlugRule.IsValid(normalizedOriginId))
        {
            return Result<AdminShippingOriginResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        var sellerId = FinancialScope.TarheElahi;
        var origin = await store.GetOriginBySlugForSellerAsync(normalizedOriginId!, sellerId, ct);
        if (origin?.RegionId is null)
        {
            return Result<AdminShippingOriginResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        var region = await store.GetRegionByIdAsync(origin.RegionId.Value, sellerId, ct);
        if (region is null)
        {
            return Result<AdminShippingOriginResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        var originIdsWithSettings = await store.GetOriginIdsWithSettingsAsync([origin.Id], ct);
        var (city, province) = await ShippingOriginGeographyResolver.LoadForOriginAsync(geographyStore, origin, ct);

        return Result<AdminShippingOriginResponse>.Success(
            ShippingOriginMapper.ToAdminOriginResponse(
                origin,
                region,
                originIdsWithSettings.Contains(origin.Id),
                city,
                province));
    }
}
