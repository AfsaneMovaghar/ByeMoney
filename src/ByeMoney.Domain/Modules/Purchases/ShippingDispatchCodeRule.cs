using System.Collections.Frozen;
using System.Text.RegularExpressions;
using ByeMoney.Domain.Common.Exceptions;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// قاعدهٔ کد شرکت حمل و نوع سرویس پستکس: حروف بزرگ انگلیسی، عدد و خط زیر (حداکثر ۳۲ نویسه).
/// ورودی نامعتبر رد می‌شود و به مقدار پیش‌فرض برگردانده نمی‌شود.
/// سازگاری شرکت‌های شناخته‌شده با سرویس‌های فعال پستکس بررسی می‌شود، اما شرکت‌های آیندهٔ منطبق با الگو مجاز می‌مانند.
/// </summary>
public static partial class ShippingDispatchCodeRule
{
    public const int MaxLength = 32;
    public const string Pattern = "^[A-Z][A-Z0-9_]{0,31}$";
    public const string DefaultCourier = "IR_POST";
    public const string DefaultServiceType = "EXPRESS";

    // مرجع: پاسخ واقعی GET /api/v1/common/shipping-methods در docs/reference/Postex-API.md (بند ۹.۳).
    public static readonly IReadOnlyDictionary<string, IReadOnlySet<string>> KnownCourierServices =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal)
        {
            ["IR_POST"] = CreateSet("EXPRESS", "PRIORITY", "POSTEXPRESS"),
            ["CHAPAR"] = CreateSet("CHAPAR"),
            ["DEKAPOST"] = CreateSet(
                "DEKBETCITY",
                "DEKINCITY",
                "DEKBARBETCITY",
                "DEKBARINCITY",
                "DEKBACHBETCITY",
                "DEKBACHINCITY"),
            ["POSTBAR"] = CreateSet("POSTBAR_EXPRESS"),
            ["POSTEX_EXPRESS"] = CreateSet("DGX_GOLD", "DGX_STANDARD", "DGX_BUSINESS"),
            ["COREPOSTING"] = CreateSet("COREPOSTING_GOLD", "COREPOSTING_CARD"),
            ["BAREXPRESS"] = CreateSet("T2D", "T2T")
        }.ToFrozenDictionary(StringComparer.Ordinal);

    public static bool TryNormalize(string? value, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var candidate = value.Trim().ToUpperInvariant();
        if (candidate.Length > MaxLength || !DispatchCodeRegex().IsMatch(candidate))
        {
            return false;
        }

        normalized = candidate;
        return true;
    }

    public static string RequireNormalized(string? value, string errorMessage)
    {
        if (!TryNormalize(value, out var normalized))
        {
            throw new DomainException(errorMessage);
        }

        return normalized;
    }

    /// <summary>
    /// برای شرکت‌های حمل شناخته‌شده فقط سرویس‌های همان شرکت مجاز است.
    /// برای شرکت‌های حمل جدید/ناشناخته که با الگوی استاندارد هم‌خوانی دارند، بررسی محدودکننده اعمال نمی‌شود.
    /// </summary>
    public static bool IsCourierServiceCompatible(string normalizedCourierCode, string normalizedServiceType)
    {
        if (!KnownCourierServices.TryGetValue(normalizedCourierCode, out var allowedServices))
        {
            return true;
        }

        return allowedServices.Contains(normalizedServiceType);
    }

    private static IReadOnlySet<string> CreateSet(params string[] values) =>
        values.ToFrozenSet(StringComparer.Ordinal);

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex DispatchCodeRegex();
}
