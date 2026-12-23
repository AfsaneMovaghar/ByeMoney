using System.Text.Json;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Resources;

namespace ByeMoney.Application.Modules.Geography.Services;

/// <summary>
/// گزارش تطبیق فقط‌خواندنی میان مجموعهٔ معتبر بای‌مانی/پستکس و snapshot کنترل‌شدهٔ Strapi.
/// تطبیق صرفاً براساس <c>externalId</c> (معادل <c>PostexCode</c>) و سازگاری کامل رابطهٔ استان است؛
/// هیچ تطبیق حدسی براساس نام و هیچ کد/نام/تعداد هاردکدی وجود ندارد.
/// </summary>
public sealed class GeographyReconciliationService
{
    public StrapiReconciliationReportDto Reconcile(
        IReadOnlyList<PostexProvinceDto> targetProvinces,
        StrapiLocalitySnapshotDto strapiSnapshot)
    {
        var items = new List<StrapiReconciliationItemDto>();

        var targetProvinceByCode = targetProvinces.ToDictionary(p => p.PostexCode);
        var targetCityByCode = new Dictionary<int, (PostexCityDto City, int ProvinceCode)>();
        foreach (var province in targetProvinces)
        {
            foreach (var city in province.Cities)
            {
                targetCityByCode[city.PostexCode] = (city, province.PostexCode);
            }
        }

        var strapiProvinceByCode = new Dictionary<int, StrapiProvinceEntry>();
        var strapiProvinceCodeById = new Dictionary<long, int>();
        var ambiguousProvinceIds = new HashSet<long>();
        var duplicateProvinceCodes = new HashSet<int>();
        var seenProvinceCodes = new HashSet<int>();

        var matchedProvinces = 0;
        var matchedCities = 0;
        var provinceNameDiffs = 0;
        var cityNameDiffs = 0;
        var cityProvinceMismatches = 0;
        var invalidOrDuplicateCodes = 0;
        var provincesOnlyInByeMoney = 0;
        var provincesOnlyInStrapi = 0;
        var citiesOnlyInByeMoney = 0;
        var citiesOnlyInStrapi = 0;
        var possibleStaticBootstrapCities = 0;

        foreach (var rawProvince in strapiSnapshot.Provinces ?? [])
        {
            if (rawProvince is null)
            {
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.InvalidCode,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    ApplicationErrors.GeographyReconcile_ProvinceNull));
                continue;
            }

            var trimmedName = NormalizeOptionalName(rawProvince.Name);
            if (!GeographyValidationHelper.TryReadStrictPositiveInt(rawProvince.ExternalId, out var provinceCode))
            {
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.InvalidCode,
                    null,
                    null,
                    null,
                    trimmedName,
                    null,
                    rawProvince.Id,
                    rawProvince.DocumentId,
                    ApplicationErrors.GeographyReconcile_ProvinceInvalidCode));

                if (rawProvince.Id is > 0)
                {
                    ambiguousProvinceIds.Add(rawProvince.Id.Value);
                    strapiProvinceCodeById.Remove(rawProvince.Id.Value);
                }

                continue;
            }

            if (rawProvince.Id is > 0)
            {
                var provId = rawProvince.Id.Value;
                if (ambiguousProvinceIds.Contains(provId))
                {
                    // پیش‌تر به‌عنوان شناسهٔ مبهم علامت خورده است.
                }
                else if (strapiProvinceCodeById.TryGetValue(provId, out _))
                {
                    ambiguousProvinceIds.Add(provId);
                    strapiProvinceCodeById.Remove(provId);
                }
                else
                {
                    strapiProvinceCodeById[provId] = provinceCode;
                }
            }

            if (trimmedName is null)
            {
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.InvalidName,
                    provinceCode,
                    null,
                    null,
                    rawProvince.Name,
                    null,
                    rawProvince.Id,
                    rawProvince.DocumentId,
                    ApplicationErrors.GeographyReconcile_ProvinceInvalidName));
            }

            if (!seenProvinceCodes.Add(provinceCode))
            {
                duplicateProvinceCodes.Add(provinceCode);
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.DuplicateCode,
                    provinceCode,
                    null,
                    null,
                    trimmedName,
                    null,
                    rawProvince.Id,
                    rawProvince.DocumentId,
                    ApplicationErrors.GeographyReconcile_ProvinceDuplicateCode));
                continue;
            }

            strapiProvinceByCode[provinceCode] = new StrapiProvinceEntry(
                rawProvince.Id,
                rawProvince.DocumentId,
                provinceCode,
                trimmedName);
        }

        foreach (var entry in strapiProvinceByCode.Values.OrderBy(p => p.ExternalId))
        {
            if (duplicateProvinceCodes.Contains(entry.ExternalId))
            {
                continue;
            }

            if (!targetProvinceByCode.TryGetValue(entry.ExternalId, out var targetProvince))
            {
                provincesOnlyInStrapi++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.OnlyInStrapi,
                    entry.ExternalId,
                    null,
                    null,
                    entry.Name,
                    null,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_ProvinceOnlyInStrapi));
                continue;
            }

            if (string.Equals(entry.Name, targetProvince.Name, StringComparison.Ordinal))
            {
                matchedProvinces++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.Matched,
                    entry.ExternalId,
                    null,
                    null,
                    entry.Name,
                    targetProvince.Name,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_ProvinceMatched));
            }
            else
            {
                provinceNameDiffs++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.NameDifference,
                    entry.ExternalId,
                    null,
                    null,
                    entry.Name,
                    targetProvince.Name,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_ProvinceNameDiff));
            }
        }

        foreach (var targetProvince in targetProvinces.OrderBy(p => p.PostexCode))
        {
            if (!strapiProvinceByCode.ContainsKey(targetProvince.PostexCode))
            {
                provincesOnlyInByeMoney++;
                items.Add(Item(
                    GeographyEntityTypes.Province,
                    StrapiReconciliationCategories.OnlyInByeMoney,
                    targetProvince.PostexCode,
                    null,
                    null,
                    null,
                    targetProvince.Name,
                    null,
                    null,
                    ApplicationErrors.GeographyReconcile_ProvinceOnlyInByeMoney));
            }
        }

        var strapiCityByCode = new Dictionary<int, StrapiCityEntry>();
        var duplicateCityCodes = new HashSet<int>();
        var seenCityCodes = new HashSet<int>();

        foreach (var rawCity in strapiSnapshot.Cities ?? [])
        {
            if (rawCity is null)
            {
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.InvalidCode,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    null,
                    ApplicationErrors.GeographyReconcile_CityNull));
                continue;
            }

            var trimmedName = NormalizeOptionalName(rawCity.Name);
            if (!GeographyValidationHelper.TryReadStrictPositiveInt(rawCity.ExternalId, out var cityCode))
            {
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.InvalidCode,
                    null,
                    null,
                    null,
                    trimmedName,
                    null,
                    rawCity.Id,
                    rawCity.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityInvalidCode));
                continue;
            }

            if (trimmedName is null)
            {
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.InvalidName,
                    cityCode,
                    null,
                    null,
                    rawCity.Name,
                    null,
                    rawCity.Id,
                    rawCity.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityInvalidName));
            }

            if (!seenCityCodes.Add(cityCode))
            {
                duplicateCityCodes.Add(cityCode);
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.DuplicateCode,
                    cityCode,
                    null,
                    null,
                    trimmedName,
                    null,
                    rawCity.Id,
                    rawCity.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityDuplicateCode));
                continue;
            }

            var provinceResolution = ResolveStrapiCityProvinceCode(
                rawCity.ProvinceExternalId,
                rawCity.ProvinceId,
                strapiProvinceByCode,
                duplicateProvinceCodes,
                strapiProvinceCodeById,
                ambiguousProvinceIds);

            strapiCityByCode[cityCode] = new StrapiCityEntry(
                rawCity.Id,
                rawCity.DocumentId,
                cityCode,
                trimmedName,
                provinceResolution);
        }

        foreach (var entry in strapiCityByCode.Values.OrderBy(c => c.ExternalId))
        {
            if (duplicateCityCodes.Contains(entry.ExternalId))
            {
                continue;
            }

            var strapiProvinceCode = entry.ProvinceResolution.ProvinceExternalId;
            var hasTarget = targetCityByCode.TryGetValue(entry.ExternalId, out var target);

            if (entry.ProvinceResolution.Status == ProvinceRelationStatus.Missing)
            {
                possibleStaticBootstrapCities++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.PossibleStaticBootstrapCity,
                    entry.ExternalId,
                    null,
                    hasTarget ? target.ProvinceCode : null,
                    entry.Name,
                    hasTarget ? target.City.Name : null,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityBootstrapNoProvince));
            }
            else if (entry.ProvinceResolution.Status == ProvinceRelationStatus.Broken)
            {
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.BrokenProvinceRelation,
                    entry.ExternalId,
                    strapiProvinceCode,
                    hasTarget ? target.ProvinceCode : null,
                    entry.Name,
                    hasTarget ? target.City.Name : null,
                    entry.Id,
                    entry.DocumentId,
                    entry.ProvinceResolution.Message ?? ApplicationErrors.GeographyReconcile_CityBrokenProvinceRelation));
            }

            if (!hasTarget)
            {
                citiesOnlyInStrapi++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.OnlyInStrapi,
                    entry.ExternalId,
                    strapiProvinceCode,
                    null,
                    entry.Name,
                    null,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityOnlyInStrapi));
                continue;
            }

            if (entry.ProvinceResolution.Status == ProvinceRelationStatus.Resolved &&
                strapiProvinceCode != target.ProvinceCode)
            {
                cityProvinceMismatches++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.ProvinceMismatch,
                    entry.ExternalId,
                    strapiProvinceCode,
                    target.ProvinceCode,
                    entry.Name,
                    target.City.Name,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityProvinceMismatch));
            }

            var hasNameMatch = string.Equals(entry.Name, target.City.Name, StringComparison.Ordinal);
            if (!hasNameMatch)
            {
                cityNameDiffs++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.NameDifference,
                    entry.ExternalId,
                    strapiProvinceCode,
                    target.ProvinceCode,
                    entry.Name,
                    target.City.Name,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityNameDiff));
            }

            if (entry.ProvinceResolution.Status == ProvinceRelationStatus.Resolved &&
                strapiProvinceCode == target.ProvinceCode &&
                hasNameMatch)
            {
                matchedCities++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.Matched,
                    entry.ExternalId,
                    strapiProvinceCode,
                    target.ProvinceCode,
                    entry.Name,
                    target.City.Name,
                    entry.Id,
                    entry.DocumentId,
                    ApplicationErrors.GeographyReconcile_CityMatched));
            }
        }

        foreach (var targetCity in targetCityByCode.Values.OrderBy(c => c.City.PostexCode))
        {
            if (!strapiCityByCode.ContainsKey(targetCity.City.PostexCode))
            {
                citiesOnlyInByeMoney++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.OnlyInByeMoney,
                    targetCity.City.PostexCode,
                    null,
                    targetCity.ProvinceCode,
                    null,
                    targetCity.City.Name,
                    null,
                    null,
                    ApplicationErrors.GeographyReconcile_CityOnlyInByeMoney));
            }
        }

        var summary = new StrapiReconciliationSummaryDto(
            matchedProvinces,
            matchedCities,
            provinceNameDiffs,
            cityNameDiffs,
            cityProvinceMismatches,
            invalidOrDuplicateCodes,
            provincesOnlyInByeMoney,
            provincesOnlyInStrapi,
            citiesOnlyInByeMoney,
            citiesOnlyInStrapi,
            possibleStaticBootstrapCities);

        return new StrapiReconciliationReportDto(summary, items);
    }

    private static ProvinceResolution ResolveStrapiCityProvinceCode(
        JsonElement? provinceExternalId,
        JsonElement? provinceId,
        Dictionary<int, StrapiProvinceEntry> strapiProvinceByCode,
        HashSet<int> duplicateProvinceCodes,
        Dictionary<long, int> strapiProvinceCodeById,
        HashSet<long> ambiguousProvinceIds)
    {
        var hasExternal = GeographyValidationHelper.HasJsonValue(provinceExternalId);
        var hasId = GeographyValidationHelper.HasJsonValue(provinceId);

        if (!hasExternal && !hasId)
        {
            return new ProvinceResolution(ProvinceRelationStatus.Missing, null, null);
        }

        int? parsedExternalId = null;
        if (hasExternal)
        {
            if (!GeographyValidationHelper.TryReadStrictPositiveInt(provinceExternalId, out var externalValue))
            {
                return new ProvinceResolution(
                    ProvinceRelationStatus.Broken,
                    null,
                    ApplicationErrors.GeographyReconcile_CityBrokenProvinceRelation);
            }

            parsedExternalId = externalValue;
        }

        int? mappedExternalIdFromProvinceId = null;
        if (hasId)
        {
            if (!GeographyValidationHelper.TryReadStrictPositiveLong(provinceId, out var idValue))
            {
                return new ProvinceResolution(
                    ProvinceRelationStatus.Broken,
                    parsedExternalId,
                    ApplicationErrors.GeographyReconcile_CityBrokenProvinceRelation);
            }

            if (ambiguousProvinceIds.Contains(idValue))
            {
                return new ProvinceResolution(
                    ProvinceRelationStatus.Broken,
                    parsedExternalId,
                    ApplicationErrors.GeographyReconcile_CityProvinceAmbiguousInSnapshot);
            }

            if (!strapiProvinceCodeById.TryGetValue(idValue, out var mappedCode))
            {
                return new ProvinceResolution(
                    ProvinceRelationStatus.Broken,
                    parsedExternalId,
                    ApplicationErrors.GeographyReconcile_CityProvinceMissingInSnapshot);
            }

            mappedExternalIdFromProvinceId = mappedCode;
        }

        if (parsedExternalId.HasValue &&
            mappedExternalIdFromProvinceId.HasValue &&
            parsedExternalId.Value != mappedExternalIdFromProvinceId.Value)
        {
            return new ProvinceResolution(
                ProvinceRelationStatus.Broken,
                parsedExternalId,
                ApplicationErrors.GeographyReconcile_CityProvinceIdMismatch);
        }

        var effectiveExternalId = parsedExternalId ?? mappedExternalIdFromProvinceId!.Value;

        if (duplicateProvinceCodes.Contains(effectiveExternalId))
        {
            return new ProvinceResolution(
                ProvinceRelationStatus.Broken,
                effectiveExternalId,
                ApplicationErrors.GeographyReconcile_CityProvinceAmbiguousInSnapshot);
        }

        if (!strapiProvinceByCode.ContainsKey(effectiveExternalId))
        {
            return new ProvinceResolution(
                ProvinceRelationStatus.Broken,
                effectiveExternalId,
                ApplicationErrors.GeographyReconcile_CityProvinceMissingInSnapshot);
        }

        return new ProvinceResolution(ProvinceRelationStatus.Resolved, effectiveExternalId, null);
    }

    private static string? NormalizeOptionalName(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : name.Trim();

    private static StrapiReconciliationItemDto Item(
        string entityType,
        string category,
        int? postexCode,
        int? strapiProvinceCode,
        int? targetProvinceCode,
        string? strapiName,
        string? targetName,
        long? strapiId,
        string? strapiDocumentId,
        string message) =>
        new(
            entityType,
            category,
            postexCode,
            strapiProvinceCode,
            targetProvinceCode,
            strapiName,
            targetName,
            strapiId,
            strapiDocumentId,
            message);

    private enum ProvinceRelationStatus
    {
        Missing,
        Resolved,
        Broken
    }

    private sealed record ProvinceResolution(
        ProvinceRelationStatus Status,
        int? ProvinceExternalId,
        string? Message);

    private sealed record StrapiProvinceEntry(
        long? Id,
        string? DocumentId,
        int ExternalId,
        string? Name);

    private sealed record StrapiCityEntry(
        long? Id,
        string? DocumentId,
        int ExternalId,
        string? Name,
        ProvinceResolution ProvinceResolution);
}
