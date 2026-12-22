using System.Text.Json;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Domain.Modules.Geography;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

/// <summary>
/// پارسر سخت‌گیرانهٔ پاسخ <c>GET /api/v1/locality/cities/all</c> پستکس.
/// هیچ رکورد نامعتبری بی‌صدا نادیده گرفته نمی‌شود و اطلاعات خام پاسخ در خطاها ثبت نمی‌شود.
/// </summary>
public static class PostexLocalityParser
{
    public static PostexLocalityFetchResult Parse(string? body, int httpStatusCode)
    {
        if (httpStatusCode < 200 || httpStatusCode >= 300)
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
                new GeographyIssueDto(
                    GeographyIssueCodes.EmptyResponse,
                    GeographyEntityTypes.Payload,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "پاسخ سرویس پستکس خالی است."));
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
                new GeographyIssueDto(
                    GeographyIssueCodes.InvalidJson,
                    GeographyEntityTypes.Payload,
                    null,
                    null,
                    null,
                    null,
                    null,
                    "پاسخ سرویس پستکس JSON معتبر نیست."));
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return InvalidPayload(
                    httpStatusCode,
                    new GeographyIssueDto(
                        GeographyIssueCodes.InvalidRoot,
                        GeographyEntityTypes.Payload,
                        null,
                        null,
                        null,
                        null,
                        null,
                        "ساختار ریشهٔ پاسخ پستکس باید آرایه‌ای از استان‌ها باشد."));
            }

            if (document.RootElement.GetArrayLength() == 0)
            {
                return InvalidPayload(
                    httpStatusCode,
                    new GeographyIssueDto(
                        GeographyIssueCodes.EmptyProvincesArray,
                        GeographyEntityTypes.Payload,
                        null,
                        null,
                        null,
                        null,
                        null,
                        "فهرست استان‌های دریافت‌شده از پستکس خالی است."));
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
                "عضو استان در پاسخ پستکس شیء JSON معتبر نیست."));
            return;
        }

        var hasValidCode = TryReadPositiveInt(provinceElement, "id", out var provinceCode);
        if (!hasValidCode)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidProvinceCode,
                GeographyEntityTypes.Province,
                null,
                TryReadRawName(provinceElement),
                null,
                "کد پستکس استان نامعتبر است."));
        }
        else if (!seenProvinceCodes.Add(provinceCode))
        {
            issues.Add(Issue(
                GeographyIssueCodes.DuplicateProvinceCode,
                GeographyEntityTypes.Province,
                provinceCode,
                TryReadRawName(provinceElement),
                null,
                "کد پستکس استان در پاسخ تکراری است."));
        }

        var hasValidName = TryReadValidName(provinceElement, Province.NameMaxLength, out var provinceName);
        if (!hasValidName)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidProvinceName,
                GeographyEntityTypes.Province,
                hasValidCode ? provinceCode : null,
                TryReadRawName(provinceElement),
                null,
                "نام استان در پاسخ پستکس خالی یا خارج از طول مجاز است."));
        }

        if (!provinceElement.TryGetProperty("cities", out var citiesElement) ||
            citiesElement.ValueKind != JsonValueKind.Array)
        {
            issues.Add(Issue(
                GeographyIssueCodes.MissingCitiesArray,
                GeographyEntityTypes.Province,
                hasValidCode ? provinceCode : null,
                hasValidName ? provinceName : TryReadRawName(provinceElement),
                null,
                "فهرست شهرهای استان در پاسخ پستکس وجود ندارد یا آرایه نیست."));
            return;
        }

        if (citiesElement.GetArrayLength() == 0)
        {
            issues.Add(Issue(
                GeographyIssueCodes.EmptyCitiesArray,
                GeographyEntityTypes.Province,
                hasValidCode ? provinceCode : null,
                hasValidName ? provinceName : TryReadRawName(provinceElement),
                null,
                "فهرست شهرهای استان در پاسخ پستکس خالی است."));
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
                "عضو شهر در پاسخ پستکس شیء JSON معتبر نیست."));
            return;
        }

        var hasValidCode = TryReadPositiveInt(cityElement, "id", out var cityCode);
        if (!hasValidCode)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidCityCode,
                GeographyEntityTypes.City,
                null,
                TryReadRawName(cityElement),
                provinceCode,
                "کد پستکس شهر نامعتبر است."));
        }
        else if (!seenCityCodes.Add(cityCode))
        {
            issues.Add(Issue(
                GeographyIssueCodes.DuplicateCityCode,
                GeographyEntityTypes.City,
                cityCode,
                TryReadRawName(cityElement),
                provinceCode,
                "کد پستکس شهر در پاسخ تکراری است."));
        }

        var hasValidName = TryReadValidName(cityElement, City.NameMaxLength, out var cityName);
        if (!hasValidName)
        {
            issues.Add(Issue(
                GeographyIssueCodes.InvalidCityName,
                GeographyEntityTypes.City,
                hasValidCode ? cityCode : null,
                TryReadRawName(cityElement),
                provinceCode,
                "نام شهر در پاسخ پستکس خالی یا خارج از طول مجاز است."));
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

        return TryReadStrictPositiveInt(property, out value);
    }

    public static bool TryReadStrictPositiveInt(JsonElement element, out int value)
    {
        value = 0;
        if (element.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        var raw = element.GetRawText();
        if (raw.IndexOfAny(['.', 'e', 'E']) >= 0)
        {
            return false;
        }

        if (!element.TryGetInt32(out value) || value < 1)
        {
            value = 0;
            return false;
        }

        return true;
    }

    private static bool TryReadValidName(JsonElement obj, int maxLength, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty("name", out var property) || property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        var raw = property.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length > maxLength)
        {
            return false;
        }

        value = trimmed;
        return true;
    }

    private static string? TryReadRawName(JsonElement obj)
    {
        if (!obj.TryGetProperty("name", out var property) || property.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var raw = property.GetString()?.Trim();
        if (string.IsNullOrEmpty(raw))
        {
            return null;
        }

        return raw.Length <= Province.NameMaxLength ? raw : raw[..Province.NameMaxLength];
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
