using System.Globalization;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using Microsoft.Extensions.Configuration;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration;

/// <summary>
/// پروفایل‌های فرستندهٔ فعلی را مستقیماً از بخش پیکربندی <c>Postex:Origins</c> می‌خواند
/// تا مقادیر پیش‌فرض ساختگی <see cref="PostexSenderOptions"/> هرگز به‌عنوان دادهٔ واقعی وارد نشوند.
/// </summary>
public sealed class PostexLegacyOriginReader(IConfiguration configuration) : IPostexLegacyOriginReader
{
    public IReadOnlyDictionary<string, LegacyPostexSenderData> ReadConfiguredOrigins()
    {
        var result = new Dictionary<string, LegacyPostexSenderData>(StringComparer.OrdinalIgnoreCase);
        var originsSection = configuration.GetSection($"{PostexOptions.SectionName}:Origins");
        var children = originsSection.GetChildren().ToArray();

        if (children.Length > 0)
        {
            foreach (var child in children)
            {
                var key = child.Key.Trim();
                if (string.IsNullOrEmpty(key))
                {
                    continue;
                }

                result[key] = ReadSenderSection(child);
            }

            return result;
        }

        // سازگاری عقب‌رو: اگر Postex:Origins خالی باشد، Postex:Sender به‌عنوان ramsar گزارش می‌شود.
        var legacySenderSection = configuration.GetSection($"{PostexOptions.SectionName}:Sender");
        if (legacySenderSection.Exists() && legacySenderSection.GetChildren().Any())
        {
            result[PostexOptions.DefaultOriginId] = ReadSenderSection(legacySenderSection);
        }

        return result;
    }

    private static LegacyPostexSenderData ReadSenderSection(IConfigurationSection section) =>
        new(
            FirstName: section["FirstName"],
            LastName: section["LastName"],
            MobileNo: section["MobileNo"],
            TelephoneNo: section["TelephoneNo"],
            CompanyName: section["CompanyName"],
            NationalCode: section["NationalCode"],
            Address: section["Address"],
            CityId: ParseInt(section["CityId"]),
            CityName: section["CityName"],
            PostCode: section["PostCode"],
            Lat: ParseDouble(section["Lat"]),
            Lon: ParseDouble(section["Lon"]));

    private static int? ParseInt(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : null;
    }

    private static double? ParseDouble(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // NaN distinguishes a malformed configured value from an absent coordinate.
        // The import validator rejects it; it is never persisted or returned in the report.
        return double.TryParse(value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : double.NaN;
    }
}
