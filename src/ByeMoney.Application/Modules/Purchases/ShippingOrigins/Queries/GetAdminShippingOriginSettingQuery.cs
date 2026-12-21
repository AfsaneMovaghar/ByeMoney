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

public sealed record GetAdminShippingOriginSettingQuery(string OriginId)
    : IRequest<Result<AdminShippingOriginSettingResponse>>;

public sealed class GetAdminShippingOriginSettingQueryHandler(IShippingOriginStore store)
    : IRequestHandler<GetAdminShippingOriginSettingQuery, Result<AdminShippingOriginSettingResponse>>
{
    public async Task<Result<AdminShippingOriginSettingResponse>> Handle(
        GetAdminShippingOriginSettingQuery request,
        CancellationToken ct)
    {
        var normalizedOriginId = request.OriginId?.Trim();
        if (!ShippingSlugRule.IsValid(normalizedOriginId))
        {
            return Result<AdminShippingOriginSettingResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        var origin = await store.GetOriginBySlugForSellerAsync(
            normalizedOriginId!,
            FinancialScope.TarheElahi,
            ct);
        if (origin is null)
        {
            return Result<AdminShippingOriginSettingResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        var setting = await store.GetOriginSettingAsync(origin.Id, ct);
        if (setting is null)
        {
            return Result<AdminShippingOriginSettingResponse>.NotFound(
                ApplicationErrors.ShippingOriginSetting_NotFound,
                ShippingOriginErrorCodes.OriginSettingNotFound);
        }

        return Result<AdminShippingOriginSettingResponse>.Success(
            ShippingOriginMapper.ToAdminOriginSettingResponse(origin, setting));
    }
}
