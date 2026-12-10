using System.Globalization;

namespace ByeMoney.Domain.Modules.Settings;

/// <summary>
/// نرخ مرجع: تعداد ریال صحیح به‌ازای یک نور. صفر، خالی، اعشاری و خارج از ظرفیت ستون پذیرفته نمی‌شود.
/// </summary>
public static class RialToNoorRate
{
    public const decimal Maximum = 999_999_999_999_999_999m;

    public static bool TryParse(string? value, out decimal rate)
    {
        rate = 0m;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        if (!decimal.TryParse(value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed))
        {
            return false;
        }

        if (parsed <= 0 || parsed > Maximum || decimal.Truncate(parsed) != parsed)
        {
            return false;
        }

        rate = parsed;
        return true;
    }
}
