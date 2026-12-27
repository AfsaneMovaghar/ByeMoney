using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

public sealed record ResolvedSenderGeography(City City, Province? Province);

public static class ShippingOriginGeographyResolver
{
    public static async Task<Result<ResolvedSenderGeography>> ResolveForSelectionAsync(
        IGeographyStore geographyStore,
        Guid provinceId,
        Guid internalCityId,
        CancellationToken ct)
    {
        var city = await geographyStore.GetCityByIdReadOnlyAsync(new CityId(internalCityId), ct);
        if (city is null)
        {
            return Result<ResolvedSenderGeography>.NotFound(
                ApplicationErrors.ShippingOrigin_SenderCityNotFound,
                ShippingOriginErrorCodes.CityNotFound);
        }

        if (city.ProvinceId.Value != provinceId)
        {
            return Result<ResolvedSenderGeography>.Failure(
                ApplicationErrors.ShippingOrigin_SenderCityProvinceMismatch,
                ShippingOriginErrorCodes.CityProvinceMismatch);
        }

        var province = await geographyStore.GetProvinceByIdReadOnlyAsync(city.ProvinceId, ct);
        return Result<ResolvedSenderGeography>.Success(new ResolvedSenderGeography(city, province));
    }

    public static async Task<(City? City, Province? Province)> LoadForOriginAsync(
        IGeographyStore geographyStore,
        ShippingOrigin origin,
        CancellationToken ct)
    {
        if (origin.SenderProfile?.InternalCityId is not { } internalCityId)
        {
            return (null, null);
        }

        var city = await geographyStore.GetCityByIdReadOnlyAsync(internalCityId, ct);
        if (city is null)
        {
            return (null, null);
        }

        var province = await geographyStore.GetProvinceByIdReadOnlyAsync(city.ProvinceId, ct);
        return (city, province);
    }

    public static async Task<(IReadOnlyDictionary<CityId, City> CitiesById, IReadOnlyDictionary<ProvinceId, Province> ProvincesById)> LoadForOriginsAsync(
        IGeographyStore geographyStore,
        IReadOnlyCollection<ShippingOrigin> origins,
        CancellationToken ct)
    {
        var cityIds = origins
            .Where(o => o.SenderProfile?.InternalCityId is not null)
            .Select(o => o.SenderProfile!.InternalCityId!.Value)
            .Distinct()
            .ToArray();

        if (cityIds.Length == 0)
        {
            return (
                new Dictionary<CityId, City>(),
                new Dictionary<ProvinceId, Province>());
        }

        var cities = await geographyStore.GetCitiesByIdsReadOnlyAsync(cityIds, ct);
        var citiesById = cities.ToDictionary(c => c.Id);
        var provinceIds = cities.Select(c => c.ProvinceId).Distinct().ToArray();
        var provinces = await geographyStore.GetProvincesByIdsReadOnlyAsync(provinceIds, ct);
        var provincesById = provinces.ToDictionary(p => p.Id);

        return (citiesById, provincesById);
    }
}
