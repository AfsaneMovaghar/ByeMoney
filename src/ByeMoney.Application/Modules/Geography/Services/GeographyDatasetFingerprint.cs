using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using ByeMoney.Application.Modules.Geography.DTOs;

namespace ByeMoney.Application.Modules.Geography.Services;

/// <summary>
/// اثرانگشت قطعی (SHA-256) از مجموعهٔ معتبر و مرتب‌شدهٔ استان‌ها و شهرها.
/// با قالب length-prefixed تولید می‌شود تا هیچ برخوردی از نوع جداکننده رخ ندهد.
/// </summary>
public static class GeographyDatasetFingerprint
{
    public static string Compute(IReadOnlyList<PostexProvinceDto> provinces)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        var orderedProvinces = provinces
            .OrderBy(p => p.PostexCode)
            .ToArray();

        AppendInt32(hash, orderedProvinces.Length);

        foreach (var province in orderedProvinces)
        {
            AppendInt32(hash, province.PostexCode);
            AppendString(hash, province.Name.Trim());

            var orderedCities = province.Cities
                .OrderBy(c => c.PostexCode)
                .ToArray();

            AppendInt32(hash, orderedCities.Length);

            foreach (var city in orderedCities)
            {
                AppendInt32(hash, city.PostexCode);
                AppendString(hash, city.Name.Trim());
            }
        }

        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    private static void AppendInt32(IncrementalHash hash, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        hash.AppendData(buffer);
    }

    private static void AppendString(IncrementalHash hash, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        AppendInt32(hash, bytes.Length);
        hash.AppendData(bytes);
    }
}
