using System.Text.Json;

namespace ByeMoney.Application.Modules.Geography.Services;

/// <summary>
/// ابزار مشترک اعتبارسنجی مقادیر عددی صحیح مثبت، نام و اثرانگشت در ماژول جغرافیا
/// برای جلوگیری از تکرار منطق بین پارسر پستکس، سرویس تطبیق و پرس‌وجوی مجموعه.
/// </summary>
public static class GeographyValidationHelper
{
    public static bool HasJsonValue(JsonElement? element) =>
        element.HasValue &&
        element.Value.ValueKind != JsonValueKind.Undefined &&
        element.Value.ValueKind != JsonValueKind.Null;

    public static bool TryReadStrictPositiveInt(JsonElement? element, out int value)
    {
        value = 0;
        if (!HasJsonValue(element))
        {
            return false;
        }

        return TryReadStrictPositiveInt(element!.Value, out value);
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

    public static bool TryReadStrictPositiveLong(JsonElement? element, out long value)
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

    public static bool IsValidName(string? name, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        return name.Trim().Length <= maxLength;
    }

    public static bool IsValidSha256Hex(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length != 64)
        {
            return false;
        }

        foreach (var ch in trimmed)
        {
            var isHex = (ch >= '0' && ch <= '9') ||
                        (ch >= 'a' && ch <= 'f') ||
                        (ch >= 'A' && ch <= 'F');
            if (!isHex)
            {
                return false;
            }
        }

        return true;
    }
}
