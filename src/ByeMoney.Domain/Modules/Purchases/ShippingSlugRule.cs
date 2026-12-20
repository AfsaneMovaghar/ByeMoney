using System.Text.RegularExpressions;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// قاعدهٔ شناسهٔ پایدار slug برای منطقه و مبدأ ارسال؛ هم‌راستا با الگوی <c>originId</c> در قرارداد فعلی.
/// </summary>
public static partial class ShippingSlugRule
{
    public const int MaxLength = Cart.ShippingOriginIdMaxLength;
    public const string Pattern = "^[a-z0-9]+(?:-[a-z0-9]+)*$";

    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaxLength)
        {
            return false;
        }

        return SlugRegex().IsMatch(value);
    }

    [GeneratedRegex(Pattern, RegexOptions.CultureInvariant)]
    private static partial Regex SlugRegex();
}
