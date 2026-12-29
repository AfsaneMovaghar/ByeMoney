using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

/// <summary>
/// قاعدهٔ تأییدشده برای یکتاسازی کد شهر تکراری در پاسخ پستکس.
/// تطبیق صرفاً براساس کد شهر، کد استان و مجموعهٔ دقیق نام‌های تأییدشده است.
/// </summary>
public sealed record ApprovedDuplicateCityRule(
    int CityPostexCode,
    int ProvincePostexCode,
    string CanonicalName,
    IReadOnlySet<string> AllowedNames,
    string ResolutionBasis,
    string? DisplayName = null)
{
    public string ResolvedName => string.IsNullOrWhiteSpace(DisplayName) ? CanonicalName : DisplayName;
}

/// <summary>
/// بارگذاری و اعتبارسنجی فایل پیکربندی <c>approved-duplicate-cities.json</c> (منبع جاسازی‌شده).
/// استثناهای تأییدشده به‌صورت دادهٔ متمرکز نگهداری می‌شوند تا شرط‌های پراکنده در کد ایجاد نشوند.
/// </summary>
public static class PostexApprovedDuplicateCityRules
{
    private const string ResourceSuffix = "Modules.PostexIntegration.Data.approved-duplicate-cities.json";

    private static readonly Lazy<IReadOnlyDictionary<int, ApprovedDuplicateCityRule>> DefaultRules =
        new(LoadEmbeddedRules, LazyThreadSafetyMode.ExecutionAndPublication);

    public static IReadOnlyDictionary<int, ApprovedDuplicateCityRule> Default => DefaultRules.Value;

    public static IReadOnlyDictionary<int, ApprovedDuplicateCityRule> LoadFromJson(string json)
    {
        var document = JsonSerializer.Deserialize<ApprovedDuplicateCityFile>(json)
            ?? throw new InvalidOperationException("Approved duplicate city rules file could not be deserialized.");

        if (document.Rules is null)
        {
            throw new InvalidOperationException("Approved duplicate city rules file must contain a 'rules' array.");
        }

        var map = new Dictionary<int, ApprovedDuplicateCityRule>(document.Rules.Count);
        foreach (var item in document.Rules)
        {
            if (item.CityPostexCode < 1)
            {
                throw new InvalidOperationException($"Invalid cityPostexCode '{item.CityPostexCode}' in approved duplicate rules.");
            }

            if (item.ProvincePostexCode < 1)
            {
                throw new InvalidOperationException($"Invalid provincePostexCode '{item.ProvincePostexCode}' for city '{item.CityPostexCode}'.");
            }

            if (string.IsNullOrWhiteSpace(item.CanonicalName))
            {
                throw new InvalidOperationException($"Canonical name is required for duplicate city '{item.CityPostexCode}'.");
            }

            if (item.AllowedNames is null || item.AllowedNames.Count == 0)
            {
                throw new InvalidOperationException($"Allowed names are required for duplicate city '{item.CityPostexCode}'.");
            }

            var canonicalName = item.CanonicalName.Trim();
            var allowedNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var rawName in item.AllowedNames)
            {
                if (string.IsNullOrWhiteSpace(rawName))
                {
                    throw new InvalidOperationException($"Blank allowed name in approved duplicate rule for city '{item.CityPostexCode}'.");
                }

                var trimmed = rawName.Trim();
                if (!allowedNames.Add(trimmed))
                {
                    throw new InvalidOperationException($"Duplicate allowed name '{trimmed}' in approved duplicate rule for city '{item.CityPostexCode}'.");
                }
            }

            if (!allowedNames.Contains(canonicalName))
            {
                throw new InvalidOperationException($"Canonical name '{canonicalName}' must exist in allowedNames for city '{item.CityPostexCode}'.");
            }

            var basis = string.IsNullOrWhiteSpace(item.ResolutionBasis)
                ? "approved"
                : item.ResolutionBasis.Trim();

            var displayName = string.IsNullOrWhiteSpace(item.DisplayName)
                ? null
                : item.DisplayName.Trim();

            var rule = new ApprovedDuplicateCityRule(
                item.CityPostexCode,
                item.ProvincePostexCode,
                canonicalName,
                new ReadOnlySet<string>(allowedNames),
                basis,
                displayName);

            if (!map.TryAdd(rule.CityPostexCode, rule))
            {
                throw new InvalidOperationException($"Duplicate rule entry for cityPostexCode '{rule.CityPostexCode}'.");
            }
        }

        return new ReadOnlyDictionary<int, ApprovedDuplicateCityRule>(map);
    }

    private static IReadOnlyDictionary<int, ApprovedDuplicateCityRule> LoadEmbeddedRules()
    {
        var assembly = typeof(PostexApprovedDuplicateCityRules).Assembly;
        var resourceName = assembly
            .GetManifestResourceNames()
            .SingleOrDefault(name => name.EndsWith(ResourceSuffix, StringComparison.Ordinal))
            ?? throw new InvalidOperationException($"Embedded resource ending with '{ResourceSuffix}' was not found.");

        using var stream = assembly.GetManifestResourceStream(resourceName)
            ?? throw new InvalidOperationException($"Could not open embedded resource '{resourceName}'.");
        using var reader = new StreamReader(stream);

        return LoadFromJson(reader.ReadToEnd());
    }

    private sealed class ApprovedDuplicateCityFile
    {
        [JsonPropertyName("rules")]
        public List<ApprovedDuplicateCityFileEntry>? Rules { get; set; }
    }

    private sealed class ApprovedDuplicateCityFileEntry
    {
        [JsonPropertyName("cityPostexCode")]
        public int CityPostexCode { get; set; }

        [JsonPropertyName("provincePostexCode")]
        public int ProvincePostexCode { get; set; }

        [JsonPropertyName("canonicalName")]
        public string? CanonicalName { get; set; }

        [JsonPropertyName("displayName")]
        public string? DisplayName { get; set; }

        [JsonPropertyName("allowedNames")]
        public List<string>? AllowedNames { get; set; }

        [JsonPropertyName("resolutionBasis")]
        public string? ResolutionBasis { get; set; }
    }
}
