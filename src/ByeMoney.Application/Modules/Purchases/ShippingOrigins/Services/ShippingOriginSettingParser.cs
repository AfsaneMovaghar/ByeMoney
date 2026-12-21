using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

public sealed record ParsedShippingOriginSettingValues(
    ShippingCostMode CostMode,
    decimal? FixedAmountInNoor,
    decimal? FreeShippingThresholdInNoor,
    ShippingPackagingMode PackagingMode,
    decimal PackagingAmountInNoor,
    ShippingCollectionType CollectionType,
    string CourierCode,
    string ServiceType)
{
    public ParsedShippingOriginSettingPreview ToPreview() =>
        new(
            CostMode: CostMode.ToString(),
            FixedAmountInNoor: FixedAmountInNoor,
            FreeShippingThresholdInNoor: FreeShippingThresholdInNoor,
            PackagingMode: PackagingMode.ToString(),
            PackagingAmountInNoor: PackagingAmountInNoor,
            CollectionType: ShippingCollectionTypeCodes.ToCode(CollectionType),
            CourierCode: CourierCode,
            ServiceType: ServiceType);
}

/// <summary>
/// پارس و نگاشت سخت‌گیرانهٔ مقادیر تنظیمات ارسال (قرارداد متعارف API و برچسب‌های واقعی Strapi).
/// هیچ مقدار ناشناخته یا نامعتبری به پیش‌فرض تبدیل نمی‌شود.
/// </summary>
public static partial class ShippingOriginSettingParser
{
    private static readonly Dictionary<string, string> StrapiCourierLabels = new(StringComparer.Ordinal)
    {
        ["شرکت ملی پست"] = "IR_POST",
        ["چاپار"] = "CHAPAR",
        ["دکاپست"] = "DEKAPOST",
        ["پست بار"] = "POSTBAR",
        ["پستکس وان (بین‌شهری)"] = "POSTEX_EXPRESS",
        ["پستکس وان (درون‌شهری و عادی)"] = "COREPOSTING",
        ["باراکسپرس"] = "BAREXPRESS"
    };

    private static readonly Dictionary<string, string> StrapiServiceLabels = new(StringComparer.Ordinal)
    {
        ["پست پیشتاز"] = "EXPRESS",
        ["پست ویژه"] = "PRIORITY",
        ["پست اکسپرس"] = "POSTEXPRESS",
        ["چاپار"] = "CHAPAR",
        ["پست بار اکسپرس"] = "POSTBAR_EXPRESS",
        ["پستکس وان - ویژه - بین شهری"] = "DGX_GOLD",
        ["پستکس وان - اکسپرس"] = "DGX_STANDARD",
        ["پستکس وان - سازمانی"] = "DGX_BUSINESS",
        ["پستکس وان - ویژه - درون شهری"] = "COREPOSTING_GOLD",
        ["پستکس وان - عادی"] = "COREPOSTING_CARD",
        ["دکاپیشرو بین شهری"] = "DEKBETCITY",
        ["دکاپیشرو درون شهری"] = "DEKINCITY",
        ["دکابار بین شهری"] = "DEKBARBETCITY",
        ["دکابار شهری"] = "DEKBARINCITY",
        ["پست بار کیسه‌ای - دکابار (بین شهری)"] = "DEKBACHBETCITY",
        ["پست بار کیسه‌ای - دکابار (درون شهری)"] = "DEKBACHINCITY",
        ["باراکسپرس (ترمینال به درب)"] = "T2D",
        ["باراکسپرس (ترمینال به ترمینال)"] = "T2T"
    };

    public static bool TryParseCanonicalCostMode(string? raw, out ShippingCostMode costMode)
    {
        costMode = default;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (string.Equals(text, nameof(ShippingCostMode.Fixed), StringComparison.OrdinalIgnoreCase))
        {
            costMode = ShippingCostMode.Fixed;
            return true;
        }

        if (string.Equals(text, nameof(ShippingCostMode.Postex), StringComparison.OrdinalIgnoreCase))
        {
            costMode = ShippingCostMode.Postex;
            return true;
        }

        return false;
    }

    public static bool TryParseCanonicalPackagingMode(string? raw, out ShippingPackagingMode packagingMode)
    {
        packagingMode = default;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (string.Equals(text, nameof(ShippingPackagingMode.Manual), StringComparison.OrdinalIgnoreCase))
        {
            packagingMode = ShippingPackagingMode.Manual;
            return true;
        }

        if (string.Equals(text, nameof(ShippingPackagingMode.Postex), StringComparison.OrdinalIgnoreCase))
        {
            packagingMode = ShippingPackagingMode.Postex;
            return true;
        }

        return false;
    }

    public static bool TryParseCanonicalCollectionType(string? raw, out ShippingCollectionType collectionType)
    {
        collectionType = default;
        var text = raw?.Trim();
        switch (text)
        {
            case ShippingCollectionTypeCodes.PickUp:
                collectionType = ShippingCollectionType.PickUp;
                return true;
            case ShippingCollectionTypeCodes.CourierDropOff:
                collectionType = ShippingCollectionType.CourierDropOff;
                return true;
            case ShippingCollectionTypeCodes.PostexDropOff:
                collectionType = ShippingCollectionType.PostexDropOff;
                return true;
            default:
                return false;
        }
    }

    public static bool TryParseLegacyCostMode(string? raw, out ShippingCostMode costMode)
    {
        costMode = default;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (text == "نرخ ثابت")
        {
            costMode = ShippingCostMode.Fixed;
            return true;
        }

        if (text == "پستکس (استعلام آنلاین)")
        {
            costMode = ShippingCostMode.Postex;
            return true;
        }

        return TryParseCanonicalCostMode(text, out costMode);
    }

    public static bool TryParseLegacyPackagingMode(string? raw, out ShippingPackagingMode packagingMode)
    {
        packagingMode = default;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (text == "دستی")
        {
            packagingMode = ShippingPackagingMode.Manual;
            return true;
        }

        if (text == "پستکس")
        {
            packagingMode = ShippingPackagingMode.Postex;
            return true;
        }

        return TryParseCanonicalPackagingMode(text, out packagingMode);
    }

    public static bool TryParseLegacyCollectionType(string? raw, out ShippingCollectionType collectionType)
    {
        collectionType = default;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        return text switch
        {
            "جمع‌آوری توسط پیک" => Assign(ShippingCollectionType.PickUp, out collectionType),
            "تحویل توسط خودمان" => Assign(ShippingCollectionType.CourierDropOff, out collectionType),
            "تحویل در دفتر پستی" => Assign(ShippingCollectionType.PostexDropOff, out collectionType),
            _ => TryParseCanonicalCollectionType(text.ToLowerInvariant(), out collectionType)
        };
    }

    public static bool TryParseLegacyCourierCode(string? raw, out string normalizedCode)
    {
        normalizedCode = string.Empty;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (StrapiCourierLabels.TryGetValue(text, out var mapped))
        {
            normalizedCode = mapped;
            return true;
        }

        return ShippingDispatchCodeRule.TryNormalize(text, out normalizedCode);
    }

    public static bool TryParseLegacyServiceType(string? raw, out string normalizedCode)
    {
        normalizedCode = string.Empty;
        var text = raw?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (StrapiServiceLabels.TryGetValue(text, out var mapped))
        {
            normalizedCode = mapped;
            return true;
        }

        return ShippingDispatchCodeRule.TryNormalize(text, out normalizedCode);
    }

    public static bool IsValidWholeNoorAmount(decimal amount) =>
        amount >= 0m
        && amount <= ShippingOriginSetting.MaxWholeNoorAmount
        && decimal.Truncate(amount) == amount;

    public static bool TryParseLegacySource(
        LegacyStrapiShippingSettingSource source,
        out ParsedShippingOriginSettingValues? parsed,
        out List<ImportIssueDto> issues)
    {
        parsed = null;
        issues = [];

        var hasValidCostMode = false;
        ShippingCostMode costMode = default;
        if (string.IsNullOrWhiteSpace(source.CostMode))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.MissingCostMode, ApplicationErrors.ShippingOriginSetting_CostModeRequired);
        }
        else if (!TryParseLegacyCostMode(source.CostMode, out costMode))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidCostMode, ApplicationErrors.ShippingOriginSetting_InvalidCostMode);
        }
        else
        {
            hasValidCostMode = true;
        }

        var fixedAmountState = ParseOptionalWholeAmount(source.FixedAmountInNoor, out var fixedAmount);
        if (fixedAmountState == WholeAmountParseState.Invalid)
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidFixedAmount, ApplicationErrors.ShippingOriginSetting_InvalidFixedAmount);
        }
        else if (fixedAmountState == WholeAmountParseState.Absent
                 && hasValidCostMode
                 && costMode == ShippingCostMode.Fixed)
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.FixedAmountRequired, ApplicationErrors.ShippingOriginSetting_FixedAmountRequired);
        }

        var thresholdState = ParseOptionalWholeAmount(source.FreeShippingThresholdInNoor, out var freeThreshold);
        if (thresholdState == WholeAmountParseState.Invalid)
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidFreeShippingThreshold, ApplicationErrors.ShippingOriginSetting_InvalidFreeThreshold);
        }

        ShippingPackagingMode packagingMode = default;
        if (string.IsNullOrWhiteSpace(source.PackagingMode))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.MissingPackagingMode, ApplicationErrors.ShippingOriginSetting_PackagingModeRequired);
        }
        else if (!TryParseLegacyPackagingMode(source.PackagingMode, out packagingMode))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidPackagingMode, ApplicationErrors.ShippingOriginSetting_InvalidPackagingMode);
        }

        var packagingAmountState = ParseOptionalWholeAmount(source.PackagingAmountInNoor, out var packagingAmount);
        if (packagingAmountState == WholeAmountParseState.Absent)
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.MissingPackagingAmount, ApplicationErrors.ShippingOriginSetting_PackagingAmountRequired);
        }
        else if (packagingAmountState == WholeAmountParseState.Invalid)
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidPackagingAmount, ApplicationErrors.ShippingOriginSetting_InvalidPackagingAmount);
        }

        ShippingCollectionType collectionType = default;
        if (string.IsNullOrWhiteSpace(source.CollectionType))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.MissingCollectionType, ApplicationErrors.ShippingOriginSetting_CollectionTypeRequired);
        }
        else if (!TryParseLegacyCollectionType(source.CollectionType, out collectionType))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidCollectionType, ApplicationErrors.ShippingOriginSetting_InvalidCollectionType);
        }

        var courierCode = string.Empty;
        if (string.IsNullOrWhiteSpace(source.CourierCode))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.MissingCourierCode, ApplicationErrors.ShippingOriginSetting_CourierCodeRequired);
        }
        else if (!TryParseLegacyCourierCode(source.CourierCode, out courierCode))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidCourierCode, ApplicationErrors.ShippingOriginSetting_InvalidCourierCode);
        }

        var serviceType = string.Empty;
        if (string.IsNullOrWhiteSpace(source.ServiceType))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.MissingServiceType, ApplicationErrors.ShippingOriginSetting_ServiceTypeRequired);
        }
        else if (!TryParseLegacyServiceType(source.ServiceType, out serviceType))
        {
            AddError(issues, ShippingOriginSettingImportIssueCodes.InvalidServiceType, ApplicationErrors.ShippingOriginSetting_InvalidServiceType);
        }

        if (issues.Count > 0)
        {
            return false;
        }

        parsed = new ParsedShippingOriginSettingValues(
            CostMode: costMode,
            FixedAmountInNoor: fixedAmount,
            FreeShippingThresholdInNoor: freeThreshold,
            PackagingMode: packagingMode,
            PackagingAmountInNoor: packagingAmount!.Value,
            CollectionType: collectionType,
            CourierCode: courierCode,
            ServiceType: serviceType);

        return true;
    }

    private static WholeAmountParseState ParseOptionalWholeAmount(JsonElement? raw, out decimal? parsed)
    {
        parsed = null;
        if (!raw.HasValue)
        {
            return WholeAmountParseState.Absent;
        }

        var element = raw.Value;
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return WholeAmountParseState.Absent;
        }

        string text;
        switch (element.ValueKind)
        {
            case JsonValueKind.Number:
                text = element.GetRawText().Trim();
                break;
            case JsonValueKind.String:
                text = element.GetString()?.Trim() ?? string.Empty;
                if (text.Length == 0)
                {
                    return WholeAmountParseState.Absent;
                }
                break;
            default:
                return WholeAmountParseState.Invalid;
        }

        if (!NonNegativeIntegerRegex().IsMatch(text))
        {
            return WholeAmountParseState.Invalid;
        }

        if (!decimal.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            || !IsValidWholeNoorAmount(value))
        {
            return WholeAmountParseState.Invalid;
        }

        parsed = value;
        return WholeAmountParseState.Valid;
    }

    private static bool Assign(ShippingCollectionType value, out ShippingCollectionType target)
    {
        target = value;
        return true;
    }

    private static void AddError(List<ImportIssueDto> issues, string code, string message) =>
        issues.Add(new ImportIssueDto(code, ShippingOriginImportSeverities.Error, message));

    private enum WholeAmountParseState
    {
        Absent,
        Valid,
        Invalid
    }

    [GeneratedRegex("^[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex NonNegativeIntegerRegex();
}
