using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using MediatR;

namespace ByeMoney.Application.Modules.Geography.Queries;

public sealed record GetGeographyDatasetQuery : IRequest<Result<GeographyDatasetDto>>;

public sealed class GetGeographyDatasetQueryHandler(IGeographyStore geographyStore)
    : IRequestHandler<GetGeographyDatasetQuery, Result<GeographyDatasetDto>>
{
    public const string CurrentSchemaVersion = "1";

    public async Task<Result<GeographyDatasetDto>> Handle(
        GetGeographyDatasetQuery request,
        CancellationToken ct)
    {
        var snapshot = await geographyStore.GetDatasetSnapshotAsync(ct);

        if (snapshot.Provinces.Count == 0 && snapshot.Cities.Count == 0)
        {
            return Result<GeographyDatasetDto>.Conflict(
                ApplicationErrors.Geography_DatasetEmpty,
                GeographyReadErrorCodes.DatasetEmpty);
        }

        if (snapshot.Provinces.Count == 0 || snapshot.Cities.Count == 0)
        {
            return Inconsistent();
        }

        var orderedProvinces = snapshot.Provinces
            .OrderBy(p => p.PostexCode)
            .ThenBy(p => p.Id.Value)
            .ToArray();

        var orderedCities = snapshot.Cities
            .OrderBy(c => c.PostexCode)
            .ThenBy(c => c.Id.Value)
            .ToArray();

        var provinceIds = new HashSet<Guid>();
        var provinceCodes = new HashSet<int>();
        var provinceCodeById = new Dictionary<Guid, int>(orderedProvinces.Length);
        var provinceDtos = new List<GeographyProvinceDto>(orderedProvinces.Length);

        foreach (var province in orderedProvinces)
        {
            if (province.Id.Value == Guid.Empty ||
                !provinceIds.Add(province.Id.Value) ||
                province.PostexCode < 1 ||
                !provinceCodes.Add(province.PostexCode) ||
                !GeographyValidationHelper.IsValidName(province.Name, Province.NameMaxLength))
            {
                return Inconsistent();
            }

            var normalizedName = province.Name.Trim();
            provinceCodeById[province.Id.Value] = province.PostexCode;
            provinceDtos.Add(new GeographyProvinceDto(
                province.Id.Value,
                province.PostexCode,
                normalizedName));
        }

        var cityIds = new HashSet<Guid>();
        var cityCodes = new HashSet<int>();
        var cityDtos = new List<GeographyCityDto>(orderedCities.Length);
        var citiesByProvinceId = new Dictionary<Guid, List<PostexCityDto>>(orderedProvinces.Length);

        foreach (var city in orderedCities)
        {
            if (city.Id.Value == Guid.Empty ||
                !cityIds.Add(city.Id.Value) ||
                city.ProvinceId.Value == Guid.Empty ||
                !provinceCodeById.TryGetValue(city.ProvinceId.Value, out var provincePostexCode) ||
                city.PostexCode < 1 ||
                !cityCodes.Add(city.PostexCode) ||
                !GeographyValidationHelper.IsValidName(city.Name, City.NameMaxLength))
            {
                return Inconsistent();
            }

            var normalizedName = city.Name.Trim();
            cityDtos.Add(new GeographyCityDto(
                city.Id.Value,
                city.ProvinceId.Value,
                provincePostexCode,
                city.PostexCode,
                normalizedName));

            if (!citiesByProvinceId.TryGetValue(city.ProvinceId.Value, out var bucket))
            {
                bucket = [];
                citiesByProvinceId[city.ProvinceId.Value] = bucket;
            }

            bucket.Add(new PostexCityDto(city.PostexCode, normalizedName));
        }

        // مطابق قواعد پارسر مرحله B، هیچ استانی نباید بدون شهر باشد.
        var fingerprintInput = new List<PostexProvinceDto>(provinceDtos.Count);
        foreach (var provinceDto in provinceDtos)
        {
            if (!citiesByProvinceId.TryGetValue(provinceDto.Id, out var provinceCities) ||
                provinceCities.Count == 0)
            {
                return Inconsistent();
            }

            fingerprintInput.Add(new PostexProvinceDto(
                provinceDto.PostexCode,
                provinceDto.Name,
                provinceCities));
        }

        var fingerprint = GeographyDatasetFingerprint.Compute(fingerprintInput);

        var dataset = new GeographyDatasetDto(
            CurrentSchemaVersion,
            DateTime.UtcNow,
            fingerprint,
            provinceDtos.Count,
            cityDtos.Count,
            provinceDtos,
            cityDtos);

        return Result<GeographyDatasetDto>.Success(dataset);
    }

    private static Result<GeographyDatasetDto> Inconsistent() =>
        Result<GeographyDatasetDto>.Failure(
            ApplicationErrors.Geography_DatasetInconsistent,
            GeographyReadErrorCodes.DatasetInconsistent);
}
