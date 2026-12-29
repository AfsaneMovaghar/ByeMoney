using System.Text.Json;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Geography;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

/// <summary>
/// پارسر سخت‌گیرانهٔ پاسخ <c>GET /api/v1/locality/cities/all</c> پستکس.
/// فقط پاسخ کامل HTTP 200 پذیرفته می‌شود؛ هیچ رکورد نامعتبری بی‌صدا نادیده گرفته نمی‌شود
/// و بدنهٔ خام، نام‌های نامعتبر یا اطلاعات محرمانه در خطاها ثبت نمی‌شوند.
/// </summary>
public static class PostexLocalityParser
{
    private const int OkStatusCode = 200;

    public static PostexLocalityFetchResult Parse(
        string? body,
        int httpStatusCode,
        IReadOnlyDictionary<int, ApprovedDuplicateCityRule>? approvedDuplicateRules = null)
    {
        if (httpStatusCode != OkStatusCode)
        {
            return new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Failed,
                null,
                httpStatusCode,
                []);
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return InvalidPayload(
                httpStatusCode,
                Issue(
                    GeographyIssueCodes.EmptyResponse,
                    GeographyEntityTypes.Payload,
                    null,
                    null,
                    null,
                    ApplicationErrors.GeographyParser_EmptyResponse));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return InvalidPayload(
                httpStatusCode,
                Issue(
                    GeographyIssueCodes.InvalidJson,
                    GeographyEntityTypes.Payload,
                    null,
                    null,
                    null,
                    ApplicationErrors.GeographyParser_InvalidJson));
        }

        var duplicateRules = approvedDuplicateRules ?? PostexApprovedDuplicateCityRules.Default;

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return InvalidPayload(
                    httpStatusCode,
                    Issue(
                        GeographyIssueCodes.InvalidRoot,
                        GeographyEntityTypes.Payload,
                        null,
                        null,
                        null,
                        ApplicationErrors.GeographyParser_InvalidRoot));
            }

            if (document.RootElement.GetArrayLength() == 0)
            {
                return InvalidPayload(
                    httpStatusCode,
                    Issue(
                        GeographyIssueCodes.EmptyProvincesArray,
                        GeographyEntityTypes.Payload,
                        null,
                        null,
                        null,
                        ApplicationErrors.GeographyParser_EmptyProvincesArray));
            }

            var issues = new List<GeographyIssueDto>();
            var parsedProvinces = new List<ParsedProvince>();
            var seenProvinceCodes = new HashSet<int>();
            var rawCitiesByCode = new Dictionary<int, List<RawCityEntry>>();

            foreach (var provinceElement in document.RootElement.EnumerateArray())
            {
                ParseProvince(
                    provinceElement,
                    parsedProvinces,
                    seenProvinceCodes,
                    rawCitiesByCode,
                    issues);
            }

            var resolvedCitiesByProvince = new Dictionary<int, List<PostexCityDto>>();
            var resolvedDuplicates = new List<ResolvedDuplicateCityDto>();

            foreach (var parsedProvince in parsedProvinces)
            {
                resolvedCitiesByProvince[parsedProvince.PostexCode] = [];
            }

            ResolveCityDuplicates(
                rawCitiesByCode,
                duplicateRules,
                resolvedCitiesByProvince,
                resolvedDuplicates,
                issues);

            if (issues.Count > 0)
            {
                return new PostexLocalityFetchResult(
                    PostexLocalityFetchOutcome.InvalidPayload,
                    null,
                    httpStatusCode,
                    issues);
            }

            var orderedProvinces = parsedProvinces
                .OrderBy(p => p.PostexCode)
                .Select(p => new PostexProvinceDto(
                    p.PostexCode,
                    p.Name,
                    resolvedCitiesByProvince[p.PostexCode]
                        .OrderBy(c => c.PostexCode)
                        .ToArray()))
                .ToArray();

            var orderedResolvedDuplicates = resolvedDuplicates
                .OrderBy(d => d.PostexCode)
                .ToArray();

            return new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Succeeded,
                orderedProvinces,
                httpStatusCode,
                [],
                orderedResolvedDuplicates);
        }
    }

    private static void ResolveCityDuplicates(
        Dictionary<int, List<RawCityEntry>> rawCitiesByCode,
        IReadOnlyDictionary<int, ApprovedDuplicateCityRule> approvedDuplicateRules,
        Dictionary<int, List<PostexCityDto>> resolvedCitiesByProvince,
        List<ResolvedDuplicateCityDto> resolvedDuplicates,
        List<GeographyIssueDto> issues)
    {
        foreach (var (cityCode, entries) in rawCitiesByCode.OrderBy(kv => kv.Key))
        {
            if (entries.Count == 1)
            {
                var single = entries[0];
                if (resolvedCitiesByProvince.TryGetValue(single.ProvinceCode, out var singleProvinceCities))
                {
                    singleProvinceCities.Add(new PostexCityDto(cityCode, single.Name));
                }

                continue;
            }

            var distinctProvinceCodes = entries
                .Select(e => e.ProvinceCode)
                .Distinct()
                .ToArray();

            var observedNames = entries
                .Select(e => e.Name)
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            if (distinctProvinceCodes.Length == 1)
            {
                var provinceCode = distinctProvinceCodes[0];
                if (approvedDuplicateRules.TryGetValue(cityCode, out var rule) &&
                    rule.ProvincePostexCode == provinceCode &&
                    entries.Count <= rule.AllowedNames.Count &&
                    observedNames.All(rule.AllowedNames.Contains) &&
                    observedNames.Contains(rule.CanonicalName, StringComparer.Ordinal))
                {
                    var resolvedName = rule.ResolvedName;
                    if (resolvedCitiesByProvince.TryGetValue(provinceCode, out var provinceCities))
                    {
                        provinceCities.Add(new PostexCityDto(cityCode, resolvedName));
                    }

                    resolvedDuplicates.Add(new ResolvedDuplicateCityDto(
                        cityCode,
                        provinceCode,
                        resolvedName,
                        observedNames,
                        entries.Count));
                    continue;
                }
            }

            // تکرار ناشناخته، مغایرت استان، نام جدید یا تعداد غیرمنتظره همچنان مسدودکننده است.
            foreach (var duplicate in entries.Skip(1))
            {
                issues.Add(Issue(
                    GeographyIssueCodes.DuplicateCityCode,
                    GeographyEntityTypes.City,
                    cityCode,
                    duplicate.Name,
                    duplicate.ProvinceCode,
                    ApplicationErrors.GeographyParser_DuplicateCityCode));
            }
        }
    }

    private static void ParseProvince(
        JsonElement provinceElement,
        List<ParsedProvince> provinces,
        HashSet<int> seenProvinceCodes,
        Dictionary<int, List<RawCityEntry>> rawCitiesByCode,
        List<GeographyIssueDto> issues)
    {
        if (provinceElement.ValueKind != JsonValueKind.Object)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidProvinceItem,
                GeographyEntityTypes.Province,
                null,
                null,
                null,
                ApplicationErrors.GeographyParser_InvalidProvinceItem));
            return;
        }

        var hasValidCode = TryReadPositiveInt(provinceElement, "id", out var provinceCode);
        var hasValidName = TryReadValidName(provinceElement, Province.NameMaxLength, out var provinceName);
        var safeName = hasValidName ? provinceName : null;

        var isUniqueProvince = true;
        if (!hasValidCode)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidProvinceCode,
                GeographyEntityTypes.Province,
                null,
                safeName,
                null,
                ApplicationErrors.GeographyParser_InvalidProvinceCode));
        }
        else if (!seenProvinceCodes.Add(provinceCode))
        {
            isUniqueProvince = false;
            issues.Add(Issue(
                GeographyIssueCodes.DuplicateProvinceCode,
                GeographyEntityTypes.Province,
                provinceCode,
                safeName,
                null,
                ApplicationErrors.GeographyParser_DuplicateProvinceCode));
        }

        if (!hasValidName)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidProvinceName,
                GeographyEntityTypes.Province,
                hasValidCode ? provinceCode : null,
                null,
                null,
                ApplicationErrors.GeographyParser_InvalidProvinceName));
        }

        if (!provinceElement.TryGetProperty("cities", out var citiesElement) ||
            citiesElement.ValueKind != JsonValueKind.Array)
        {
            issues.Add(Issue(
                GeographyIssueCodes.MissingCitiesArray,
                GeographyEntityTypes.Province,
                hasValidCode ? provinceCode : null,
                safeName,
                null,
                ApplicationErrors.GeographyParser_MissingCitiesArray));
            return;
        }

        if (citiesElement.GetArrayLength() == 0)
        {
            issues.Add(Issue(
                GeographyIssueCodes.EmptyCitiesArray,
                GeographyEntityTypes.Province,
                hasValidCode ? provinceCode : null,
                safeName,
                null,
                ApplicationErrors.GeographyParser_EmptyCitiesArray));
            return;
        }

        foreach (var cityElement in citiesElement.EnumerateArray())
        {
            ParseCity(
                cityElement,
                hasValidCode ? provinceCode : null,
                rawCitiesByCode,
                issues);
        }

        if (hasValidCode && hasValidName && isUniqueProvince)
        {
            provinces.Add(new ParsedProvince(provinceCode, provinceName));
        }
    }

    private static void ParseCity(
        JsonElement cityElement,
        int? provinceCode,
        Dictionary<int, List<RawCityEntry>> rawCitiesByCode,
        List<GeographyIssueDto> issues)
    {
        if (cityElement.ValueKind != JsonValueKind.Object)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidCityItem,
                GeographyEntityTypes.City,
                null,
                null,
                provinceCode,
                ApplicationErrors.GeographyParser_InvalidCityItem));
            return;
        }

        var hasValidCode = TryReadPositiveInt(cityElement, "id", out var cityCode);
        var hasValidName = TryReadValidName(cityElement, City.NameMaxLength, out var cityName);
        var safeName = hasValidName ? cityName : null;

        if (!hasValidCode)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidCityCode,
                GeographyEntityTypes.City,
                null,
                safeName,
                provinceCode,
                ApplicationErrors.GeographyParser_InvalidCityCode));
        }

        if (!hasValidName)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidCityName,
                GeographyEntityTypes.City,
                hasValidCode ? cityCode : null,
                null,
                provinceCode,
                ApplicationErrors.GeographyParser_InvalidCityName));
        }

        if (hasValidCode && hasValidName && provinceCode.HasValue)
        {
            if (!rawCitiesByCode.TryGetValue(cityCode, out var list))
            {
                list = [];
                rawCitiesByCode[cityCode] = list;
            }

            list.Add(new RawCityEntry(provinceCode.Value, cityName));
        }
    }

    private sealed record ParsedProvince(int PostexCode, string Name);

    private sealed record RawCityEntry(int ProvinceCode, string Name);

    public static bool TryReadPositiveInt(JsonElement obj, string propertyName, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out var property))
        {
            return false;
        }

        return GeographyValidationHelper.TryReadStrictPositiveInt(property, out value);
    }

    private static bool TryReadValidName(JsonElement obj, int maxLength, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty("name", out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = property.GetString();
        if (!GeographyValidationHelper.IsValidName(raw, maxLength))
        {
            return false;
        }

        value = raw!.Trim();
        return true;
    }

    private static PostexLocalityFetchResult InvalidPayload(int httpStatusCode, GeographyIssueDto issue) =>
        new(
            PostexLocalityFetchOutcome.InvalidPayload,
            null,
            httpStatusCode,
            [issue]);

    private static GeographyIssueDto Issue(
        string code,
        string entityType,
        int? postexCode,
        string? name,
        int? provincePostexCode,
        string message) =>
        new(code, entityType, postexCode, name, provincePostexCode, null, null, message);
}
