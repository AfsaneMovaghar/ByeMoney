using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Domain.Common.Generic;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

public static class ShippingOriginCatalogSync
{
    public static async Task<Result<AdminShippingOriginResponse>> AfterSaveAsync(
        Result<AdminShippingOriginResponse> result,
        ITarhElahiIntegrationClient? client,
        CancellationToken ct)
    {
        if (!result.IsSuccess || client is null || result.Value.SenderProfile?.CityId is not int cityId || cityId <= 0)
        {
            return result;
        }

        var origin = result.Value;
        var synced = await client.UpsertShippingOriginAsync(origin.OriginId, origin.DisplayName, cityId, ct);
        return Result<AdminShippingOriginResponse>.Success(origin with { CatalogSyncSucceeded = synced });
    }
}
