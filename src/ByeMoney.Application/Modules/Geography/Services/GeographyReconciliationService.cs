using System.Text.Json;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;

namespace ByeMoney.Application.Modules.Geography.Services;

/// <summary>
/// گزارش تطبیق فقط‌خواندنی میان مجموعهٔ معتبر بای‌مانی/پستکس و snapshot کنترل‌شدهٔ Strapi.
/// تطبیق صرفاً براساس <c>externalId</c> (معادل <c>PostexCode</c>) و رابطهٔ استان است؛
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
                    "رکورد استان در snapshot استرپی تهی است."));
                continue;
            }

            var trimmedName = NormalizeOptionalName(rawProvince.Name);
            if (!TryReadStrictPositiveInt(rawProvince.ExternalId, out var provinceCode))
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
                    "مقدار externalId استان در snapshot استرپی نامعتبر است."));
                continue;
            }

            if (rawProvince.Id is > 0)
            {
                strapiProvinceCodeById.TryAdd(rawProvince.Id.Value, provinceCode);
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
                    "نام استان در snapshot استرپی خالی است."));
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
                    "مقدار externalId استان در snapshot استرپی تکراری است."));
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
                    "این استان فقط در snapshot استرپی وجود دارد."));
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
                    "استان کاملاً منطبق است."));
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
                    "نام استان در Strapi و مجموعهٔ مرجع متفاوت است."));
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
                    "این استان فقط در مجموعهٔ مرجع بای‌مانی وجود دارد."));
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
                    "رکورد شهر در snapshot استرپی تهی است."));
                continue;
            }

            var trimmedName = NormalizeOptionalName(rawCity.Name);
            if (!TryReadStrictPositiveInt(rawCity.ExternalId, out var cityCode))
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
                    "مقدار externalId شهر در snapshot استرپی نامعتبر است."));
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
                    "نام شهر در snapshot استرپی خالی است."));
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
                    "مقدار externalId شهر در snapshot استرپی تکراری است."));
                continue;
            }

            var provinceResolution = ResolveStrapiCityProvinceCode(
                rawCity.ProvinceExternalId,
                rawCity.ProvinceId,
                strapiProvinceCodeById);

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
                    "این شهر در Strapi فاقد رابطهٔ استان است و احتمالاً به‌صورت ثابت/bootstrap ایجاد شده است."));
            }
            else if (entry.ProvinceResolution.Status == ProvinceRelationStatus.Broken)
            {
                invalidOrDuplicateCodes++;
                items.Add(Item(
                    GeographyEntityTypes.City,
                    StrapiReconciliationCategories.BrokenProvinceRelation,
                    entry.ExternalId,
                    null,
                    hasTarget ? target.ProvinceCode : null,
                    entry.Name,
                    hasTarget ? target.City.Name : null,
                    entry.Id,
                    entry.DocumentId,
                    "رابطهٔ استان این شهر در snapshot استرپی نامعتبر یا غیرقابل حل است."));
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
                    "این شهر فقط در snapshot استرپی وجود دارد."));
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
                    "استان منتسب به شهر در Strapi با استان مجموعهٔ مرجع مغایرت دارد."));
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
                    "نام شهر در Strapi و مجموعهٔ مرجع متفاوت است."));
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
                    "شهر کاملاً منطبق است."));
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
                    "این شهر فقط در مجموعهٔ مرجع بای‌مانی وجود دارد."));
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
        Dictionary<long, int> strapiProvinceCodeById)
    {
        var hasExternal = HasJsonValue(provinceExternalId);
        var hasId = HasJsonValue(provinceId);

        if (!hasExternal && !hasId)
        {
            return new ProvinceResolution(ProvinceRelationStatus.Missing, null);
        }

        if (hasExternal)
        {
            if (TryReadStrictPositiveInt(provinceExternalId, out var resolvedExternalId))
            {
                return new ProvinceResolution(ProvinceRelationStatus.Resolved, resolvedExternalId);
            }

            return new ProvinceResolution(ProvinceRelationStatus.Broken, null);
        }

        if (TryReadStrictPositiveLong(provinceId, out var resolvedId) &&
            strapiProvinceCodeById.TryGetValue(resolvedId, out var mappedExternalId))
        {
            return new ProvinceResolution(ProvinceRelationStatus.Resolved, mappedExternalId);
        }

        return new ProvinceResolution(ProvinceRelationStatus.Broken, null);
    }

    private static bool HasJsonValue(JsonElement? element) =>
        element.HasValue &&
        element.Value.ValueKind != JsonValueKind.Undefined &&
        element.Value.ValueKind != JsonValueKind.Null;

    private static bool TryReadStrictPositiveInt(JsonElement? element, out int value)
    {
        value = 0;
        if (!HasJsonValue(element) || element!.Value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        var raw = element.Value.GetRawText();
        if (raw.IndexOfAny(['.', 'e', 'E']) >= 0)
        {
            return false;
        }

        if (!element.Value.TryGetInt32(out value) || value < 1)
        {
            value = 0;
            return false;
        }

        return true;
    }

    private static bool TryReadStrictPositiveLong(JsonElement? element, out long value)
    {
        value = 0;
        if (!HasJsonValue(element) || element!.Value.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        var raw = element.Value.GetRawText();
        if (raw.IndexOfAny(['.', 'e', 'E']) >= 0)
        {
            return false;
        }

        if (!element.Value.TryGetInt64(out value) || value < 1)
        {
            value = 0;
            return false;
        }

        return true;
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

    private sealed record ProvinceResolution(ProvinceRelationStatus Status, int? ProvinceExternalId);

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
