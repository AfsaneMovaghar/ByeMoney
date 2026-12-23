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

    public static PostexLocalityFetchResult Parse(string? body, int httpStatusCode)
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
            var provinces = new List<PostexProvinceDto>();
            var seenProvinceCodes = new HashSet<int>();
            var seenCityCodes = new HashSet<int>();

            foreach (var provinceElement in document.RootElement.EnumerateArray())
            {
                ParseProvince(
                    provinceElement,
                    provinces,
                    seenProvinceCodes,
                    seenCityCodes,
                    issues);
            }

            if (issues.Count > 0)
            {
                return new PostexLocalityFetchResult(
                    PostexLocalityFetchOutcome.InvalidPayload,
                    null,
                    httpStatusCode,
                    issues);
            }

            return new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Succeeded,
                provinces,
                httpStatusCode,
                []);
        }
    }

    private static void ParseProvince(
        JsonElement provinceElement,
        List<PostexProvinceDto> provinces,
        HashSet<int> seenProvinceCodes,
        HashSet<int> seenCityCodes,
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

        var cities = new List<PostexCityDto>();
        foreach (var cityElement in citiesElement.EnumerateArray())
        {
            ParseCity(
                cityElement,
                hasValidCode ? provinceCode : null,
                cities,
                seenCityCodes,
                issues);
        }

        if (hasValidCode && hasValidName)
        {
            provinces.Add(new PostexProvinceDto(provinceCode, provinceName, cities));
        }
    }

    private static void ParseCity(
        JsonElement cityElement,
        int? provinceCode,
        List<PostexCityDto> cities,
        HashSet<int> seenCityCodes,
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
        else if (!seenCityCodes.Add(cityCode))
        {
            issues.Add(Issue(
                GeographyIssueCodes.DuplicateCityCode,
                GeographyEntityTypes.City,
                cityCode,
                safeName,
                provinceCode,
                ApplicationErrors.GeographyParser_DuplicateCityCode));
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

        if (hasValidCode && hasValidName)
        {
            cities.Add(new PostexCityDto(cityCode, cityName));
        }
    }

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
