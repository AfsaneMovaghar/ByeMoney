using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace ByeMoney.API.Authentication;

/// <summary>
/// منطق مشترک و زمان‌ثابت مقایسهٔ کلید سرویس در هدر <c>X-Service-Key</c>.
/// </summary>
internal static class ServiceKeyMatcher
{
    public const string ServiceKeyHeader = "X-Service-Key";
    public const string StrapiKeyName = "STRAPI_TO_BYEMONEY_SERVICE_KEY";
    public const string FrontendKeyName = "FRONTEND_TO_BYEMONEY_SERVICE_KEY";
    public const int MinimumKeyBytes = 32;

    public static bool TryGetSingleHeaderValue(IHeaderDictionary headers, out string value)
    {
        value = string.Empty;

        if (!headers.TryGetValue(ServiceKeyHeader, out var values) || values.Count != 1)
        {
            return false;
        }

        var candidate = values[0];
        if (string.IsNullOrEmpty(candidate))
        {
            return false;
        }

        value = candidate;
        return true;
    }

    public static bool Matches(string provided, string? expected)
    {
        if (string.IsNullOrEmpty(provided) ||
            string.IsNullOrEmpty(expected) ||
            Encoding.UTF8.GetByteCount(expected) < MinimumKeyBytes)
        {
            return false;
        }

        var actualHash = SHA256.HashData(Encoding.UTF8.GetBytes(provided));
        var expectedHash = SHA256.HashData(Encoding.UTF8.GetBytes(expected));
        return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
    }

    public static bool AreConfiguredKeysEqual(string? first, string? second)
    {
        if (string.IsNullOrEmpty(first) || string.IsNullOrEmpty(second))
        {
            return false;
        }

        var firstHash = SHA256.HashData(Encoding.UTF8.GetBytes(first));
        var secondHash = SHA256.HashData(Encoding.UTF8.GetBytes(second));
        return CryptographicOperations.FixedTimeEquals(firstHash, secondHash);
    }
}
