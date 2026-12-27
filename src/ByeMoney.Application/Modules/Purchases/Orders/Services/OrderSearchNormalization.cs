using System.Text;

namespace ByeMoney.Application.Modules.Purchases.Orders.Services;

public enum OrderSearchKind
{
    None = 0,
    OrderId = 1,
    Phone = 2,
    BuyerName = 3
}

public sealed record ClassifiedOrderSearch(
    OrderSearchKind Kind,
    string NormalizedTerm,
    bool AllowOrderPrefixMatch,
    Guid? ExactOrderGuid,
    IReadOnlyList<string> PhoneVariants, string? PaymentTerm = null);

public static class OrderSearchNormalization
{
    private static readonly string[] OrderPrefixes = ["cart:", "topup:", "purchase:"];

    public static string NormalizeDigits(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            sb.Append(ch switch
            {
                >= '۰' and <= '۹' => (char)('0' + (ch - '۰')),
                >= '٠' and <= '٩' => (char)('0' + (ch - '٠')),
                _ => ch
            });
        }

        return sb.ToString();
    }

    public static string NormalizePersianText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var digitsNormalized = NormalizeDigits(value)
            .Replace('ي', 'ی')
            .Replace('ك', 'ک');

        var parts = digitsNormalized.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return string.Join(' ', parts);
    }

    public static ClassifiedOrderSearch Classify(string? search, string? legacyOrderSearch = null)
    {
        var classified = ClassifyCore(search, legacyOrderSearch);
        var term = NormalizeDigits(search).Trim();
        if (term.Length is >= 1 and <= 50 && !term.Any(char.IsWhiteSpace) &&
            !term.StartsWith('#') && !OrderPrefixes.Any(p => term.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
            return classified with { PaymentTerm = term };
        return classified;
    }

    private static ClassifiedOrderSearch ClassifyCore(string? search, string? legacyOrderSearch)
    {
        var raw = !string.IsNullOrWhiteSpace(search) ? search : null;
        if (raw is null)
        {
            return ClassifyLegacyOrderSearch(legacyOrderSearch);
        }

        var normalized = NormalizePersianText(raw);
        if (string.IsNullOrEmpty(normalized))
        {
            return Empty();
        }

        var lower = normalized.ToLowerInvariant();

        if (lower.StartsWith('#'))
        {
            var body = lower[1..].Trim();
            if (string.IsNullOrEmpty(body))
            {
                return Empty();
            }

            var allowPrefix = body.Length >= 2 && IsHexOrDash(body);
            var exactGuid = Guid.TryParse(body, out var parsed) ? parsed : (Guid?)null;
            return new ClassifiedOrderSearch(OrderSearchKind.OrderId, body, allowPrefix, exactGuid, []);
        }

        foreach (var prefix in OrderPrefixes)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal))
            {
                var body = lower[prefix.Length..];
                var allowPrefix = body.Length >= 2 && IsHexOrDash(body);
                var exactGuid = Guid.TryParse(body, out var parsed) ? parsed : (Guid?)null;
                return new ClassifiedOrderSearch(OrderSearchKind.OrderId, lower, allowPrefix, exactGuid, []);
            }
        }

        if (Guid.TryParse(lower, out var fullGuid))
        {
            return new ClassifiedOrderSearch(OrderSearchKind.OrderId, lower, true, fullGuid, []);
        }

        if (lower.Length is >= 6 and <= 8 && IsMixedHexToken(lower))
        {
            return new ClassifiedOrderSearch(OrderSearchKind.OrderId, lower, true, null, []);
        }

        var compactPhone = lower.Replace(" ", string.Empty).Replace("-", string.Empty);
        if (IsPhoneQuery(compactPhone))
        {
            return new ClassifiedOrderSearch(
                OrderSearchKind.Phone,
                compactPhone,
                false,
                null,
                BuildPhoneVariants(compactPhone));
        }

        return new ClassifiedOrderSearch(OrderSearchKind.BuyerName, normalized, false, null, []);
    }

    public static ClassifiedOrderSearch ClassifyLegacyOrderSearch(string? orderSearch)
    {
        if (string.IsNullOrWhiteSpace(orderSearch))
        {
            return Empty();
        }

        var normalized = NormalizeDigits(orderSearch).Trim();
        if (normalized.StartsWith('#'))
        {
            normalized = normalized[1..].Trim();
        }

        normalized = normalized.ToLowerInvariant();
        if (string.IsNullOrEmpty(normalized))
        {
            return Empty();
        }

        var allowPrefix = normalized.Length >= 2 && IsHexOrDash(normalized);
        var exactGuid = TryExtractOrderGuid(normalized);
        return new ClassifiedOrderSearch(OrderSearchKind.OrderId, normalized, allowPrefix, exactGuid, []);
    }

    public static IReadOnlyList<string> BuildPhoneVariants(string compactPhone)
    {
        if (string.IsNullOrEmpty(compactPhone))
        {
            return [];
        }

        var variants = new HashSet<string>(StringComparer.Ordinal) { compactPhone };

        if (compactPhone.StartsWith("+98", StringComparison.Ordinal) && compactPhone.Length > 3)
        {
            var core = compactPhone[3..];
            variants.Add("98" + core);
            variants.Add("0" + core);
            variants.Add(core);
        }
        else if (compactPhone.StartsWith("98", StringComparison.Ordinal) && compactPhone.Length > 2)
        {
            var core = compactPhone[2..];
            variants.Add("+98" + core);
            variants.Add("0" + core);
            variants.Add(core);
        }
        else if (compactPhone.StartsWith("09", StringComparison.Ordinal) && compactPhone.Length >= 2)
        {
            var core = compactPhone[1..];
            variants.Add(core);
            variants.Add("+98" + core);
            variants.Add("98" + core);
        }
        else if (compactPhone.StartsWith('9') && compactPhone.Length >= 2)
        {
            variants.Add("0" + compactPhone);
            variants.Add("+98" + compactPhone);
            variants.Add("98" + compactPhone);
        }

        return [.. variants];
    }

    public static bool MatchesPhone(string? phone, IReadOnlyList<string> variants)
    {
        if (string.IsNullOrWhiteSpace(phone) || variants.Count == 0)
        {
            return false;
        }

        var normalizedPhone = NormalizeDigits(phone).Replace(" ", string.Empty).Replace("-", string.Empty);
        return variants.Any(v => normalizedPhone.Contains(v, StringComparison.Ordinal));
    }

    public static bool MatchesBuyerName(string? displayName, string normalizedSearch)
    {
        if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrEmpty(normalizedSearch))
        {
            return false;
        }

        var normalizedDisplay = NormalizePersianText(displayName);
        return normalizedDisplay.Contains(normalizedSearch, StringComparison.OrdinalIgnoreCase);
    }

    private static ClassifiedOrderSearch Empty() =>
        new(OrderSearchKind.None, string.Empty, false, null, []);

    private static bool IsHexOrDash(string value) =>
        value.All(c => char.IsAsciiHexDigit(c) || c == '-');

    private static bool IsMixedHexToken(string value) =>
        value.All(char.IsAsciiHexDigit) &&
        value.Any(char.IsAsciiDigit) &&
        value.Any(c => c is >= 'a' and <= 'f');

    private static bool IsPhoneQuery(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (value.StartsWith('+'))
        {
            return value.Length >= 2 && value[1..].All(char.IsAsciiDigit);
        }

        return value.All(char.IsAsciiDigit);
    }

    private static Guid? TryExtractOrderGuid(string normalized)
    {
        if (Guid.TryParse(normalized, out var direct))
        {
            return direct;
        }

        var colonIndex = normalized.IndexOf(':');
        if (colonIndex >= 0 && Guid.TryParse(normalized.AsSpan(colonIndex + 1), out var afterColon))
        {
            return afterColon;
        }

        return null;
    }
}
