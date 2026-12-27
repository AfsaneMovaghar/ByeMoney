using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

/// <summary>
/// کدهای خطای موتور محاسبهٔ ارسال مشترک بای‌مانی (مرحلهٔ A بدون استعلام آنلاین پستکس).
/// </summary>
public static class ShippingQuoteErrorCodes
{
    public const string InvalidInput = "SHIPPING_QUOTE_INVALID_INPUT";
    public const string MissingOriginSetting = "SHIPPING_ORIGIN_SETTING_MISSING";
    public const string InvalidOriginSetting = "SHIPPING_ORIGIN_SETTING_INVALID";
    public const string PostexQuoteRequired = "SHIPPING_POSTEX_QUOTE_REQUIRED";
    public const string PostexPackagingQuoteRequired = "SHIPPING_POSTEX_PACKAGING_QUOTE_REQUIRED";
    public const string FallbackUnavailable = "SHIPPING_FALLBACK_UNAVAILABLE";
    public const string DestinationRequired = "SHIPPING_DESTINATION_REQUIRED";
}

public static class ShippingQuoteLabels
{
    public static string Digital => ApplicationErrors.ShippingQuote_DigitalLabel;
    public static string FreeShipping => ApplicationErrors.ShippingQuote_FreeShippingLabel;
    public static string FixedShipping => ApplicationErrors.ShippingQuote_FixedShippingLabel;
    public static string FallbackShipping => ApplicationErrors.ShippingQuote_FallbackShippingLabel;
    public static string PostexShipping => ApplicationErrors.ShippingQuote_PostexLabel;
}

/// <summary>
/// نتیجهٔ محاسبهٔ هزینهٔ ارسال یک گروه (دیجیتال یا یک مبدأ فیزیکی).
/// </summary>
public sealed record ShippingGroupQuote(
    string GroupKey,
    string? ShippingOriginId,
    bool IsPhysical,
    decimal GoodsNetTotalInNoor,
    decimal PhysicalSubtotalAfterItemDiscountInNoor,
    bool IsFreeShipping,
    decimal BaseShippingAmountInNoor,
    decimal PackagingAmountInNoor,
    decimal ShippingAmountInNoor,
    decimal PayableTotalInNoor,
    string RuleLabel,
    long? EstimatedCarrierCostIrr = null,
    bool UsedFallback = false,
    string? FallbackReason = null,
    ShippingCostMode? AppliedCostMode = null,
    ShippingPackagingMode? AppliedPackagingMode = null);

/// <summary>
/// نتیجهٔ تجمیعی محاسبهٔ هزینهٔ ارسال برای همهٔ گروه‌های یک خرید.
/// </summary>
public sealed record ShippingQuoteSummary(
    IReadOnlyList<ShippingGroupQuote> Groups,
    decimal GoodsNetTotalInNoor,
    decimal TotalPackagingAmountInNoor,
    decimal TotalShippingAmountInNoor,
    decimal PayableTotalInNoor);

/// <summary>
/// موتور مشترک محاسبهٔ هزینهٔ ثابت، آستانهٔ ارسال رایگان و بسته‌بندی دستی هر مبدأ (D08، D22 و I19).
/// این سرویس خالص و بدون تماس بیرونی است؛ استعلام آنلاین پستکس در مرحلهٔ B اضافه می‌شود.
/// </summary>
public static class ShippingQuoteCalculator
{
    /// <summary>
    /// تعیین می‌کند آیا خطای استعلام پستکس ناشی از اختلال سرویس و مجاز برای استفاده از نرخ جایگزین است یا خیر.
    /// خطاهای ورودی، رد تجاری و پیکربندی هرگز مجاز به fallback نیستند.
    /// </summary>
    public static bool IsFallbackEligibleError(string? errorCode) => errorCode is
        PostexQuoteErrorCodes.Authentication
        or PostexQuoteErrorCodes.RateLimited
        or PostexQuoteErrorCodes.ServiceUnavailable
        or PostexQuoteErrorCodes.Timeout
        or PostexQuoteErrorCodes.Network
        or PostexQuoteErrorCodes.InvalidResponse;

    /// <summary>
    /// محاسبهٔ مستقل هزینهٔ ارسال برای یک گروه خام I19 (پیش‌نمایش یا گروهی).
    /// </summary>
    public static Result<ShippingGroupQuote> CalculateGroup(
        CartFactsGroup group,
        ShippingOriginSetting? originSetting,
        PostexQuotePrice? postexPrice = null,
        decimal rialToNoorRate = 0m,
        string? fallbackReason = null)
    {
        if (group is null || string.IsNullOrWhiteSpace(group.GroupKey) || group.Items is null || group.Items.Count == 0)
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_InvalidGroup,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        if (!ValidateLines(group.Items, out var validationError))
        {
            return Result<ShippingGroupQuote>.Failure(validationError!, ShippingQuoteErrorCodes.InvalidInput);
        }

        if (!ValidateGoodsTotals(group.Items, group.Totals, out validationError))
        {
            return Result<ShippingGroupQuote>.Failure(validationError!, ShippingQuoteErrorCodes.InvalidInput);
        }

        var normalizedGroupKey = group.GroupKey.Trim();
        var hasPhysicalItems = group.Items.Any(item => item.Type == ProductItemType.Product);
        if (!hasPhysicalItems)
        {
            if (group.ShippingOriginId is not null)
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_DigitalMustNotHaveOrigin,
                    ShippingQuoteErrorCodes.InvalidInput);
            }

            if (!string.Equals(normalizedGroupKey, CartFactsContracts.DigitalGroupKey, StringComparison.Ordinal))
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_GroupKeyMismatch,
                    ShippingQuoteErrorCodes.InvalidInput);
            }

            return Result<ShippingGroupQuote>.Success(
                CreateDigitalQuote(normalizedGroupKey, group.Totals.NetTotalInNoor));
        }

        if (group.Items.Any(item => item.Type != ProductItemType.Product))
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_PhysicalGroupContainsDigital,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        var normalizedOriginId = string.IsNullOrWhiteSpace(group.ShippingOriginId)
            ? null
            : group.ShippingOriginId.Trim();
        if (normalizedOriginId is null)
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_OriginIdRequired,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        if (!string.Equals(
                normalizedGroupKey,
                CartFactsContracts.OriginGroupKey(normalizedOriginId),
                StringComparison.Ordinal))
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_GroupKeyMismatch,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        return CalculatePhysicalQuote(
            normalizedGroupKey,
            normalizedOriginId,
            group.Items,
            group.Totals.NetTotalInNoor,
            originSetting,
            postexPrice,
            rialToNoorRate,
            fallbackReason);
    }

    /// <summary>
    /// محاسبهٔ هزینهٔ ارسال برای پاسخ تک‌سبد <c>carts/facts/prepare</c> (از جمله سبد مختلط).
    /// آستانهٔ ارسال رایگان فقط از ردیف‌های فیزیکی پس از تخفیف کالا و پیش از کوپن محاسبه می‌شود.
    /// </summary>
    public static Result<ShippingGroupQuote> CalculateSinglePrepare(
        CartFactsPrepareResponse response,
        ShippingOriginSetting? originSetting,
        PostexQuotePrice? postexPrice = null,
        decimal rialToNoorRate = 0m,
        string? fallbackReason = null)
    {
        if (response is null || response.Items is null || response.Items.Count == 0)
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_InvalidCartForShipping,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        if (!ValidateLines(response.Items, out var validationError))
        {
            return Result<ShippingGroupQuote>.Failure(validationError!, ShippingQuoteErrorCodes.InvalidInput);
        }

        if (!ValidateGoodsTotals(response.Items, response.Totals, out validationError))
        {
            return Result<ShippingGroupQuote>.Failure(validationError!, ShippingQuoteErrorCodes.InvalidInput);
        }

        var hasPhysicalItems = response.Items.Any(item => item.Type == ProductItemType.Product);
        if (!hasPhysicalItems)
        {
            if (response.ShippingOriginId is not null)
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_DigitalMustNotHaveOrigin,
                    ShippingQuoteErrorCodes.InvalidInput);
            }

            return Result<ShippingGroupQuote>.Success(
                CreateDigitalQuote(CartFactsContracts.DigitalGroupKey, response.Totals.NetTotalInNoor));
        }

        var originId = string.IsNullOrWhiteSpace(response.ShippingOriginId)
            ? null
            : response.ShippingOriginId.Trim();
        var groupKey = originId is null
            ? CartFactsContracts.OriginGroupKeyPrefix
            : CartFactsContracts.OriginGroupKey(originId);

        return CalculatePhysicalQuote(
            groupKey,
            originId,
            response.Items,
            response.Totals.NetTotalInNoor,
            originSetting,
            postexPrice,
            rialToNoorRate,
            fallbackReason);
    }

    /// <summary>
    /// محاسبهٔ مستقل هزینهٔ ارسال برای همهٔ گروه‌های یک خرید و جمع کل آن‌ها.
    /// رایگان‌شدن یک مبدأ هیچ اثری بر سایر مبدأها ندارد.
    /// </summary>
    public static Result<ShippingQuoteSummary> CalculateGroups(
        IReadOnlyList<CartFactsGroup> groups,
        IReadOnlyDictionary<string, ShippingOriginSetting> settingsByOriginId)
    {
        if (groups is null || groups.Count == 0 || settingsByOriginId is null)
        {
            return Result<ShippingQuoteSummary>.Failure(
                ApplicationErrors.ShippingQuote_InvalidGroupsList,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var seenOriginIds = new HashSet<string>(StringComparer.Ordinal);
        var calculated = new List<ShippingGroupQuote>(groups.Count);
        decimal goodsNetTotal = 0m;
        decimal totalPackaging = 0m;
        decimal totalShipping = 0m;

        foreach (var group in groups)
        {
            if (group is null || string.IsNullOrWhiteSpace(group.GroupKey) || !seenKeys.Add(group.GroupKey.Trim()))
            {
                return Result<ShippingQuoteSummary>.Failure(
                    ApplicationErrors.ShippingQuote_DuplicateOrInvalidGroupKey,
                    ShippingQuoteErrorCodes.InvalidInput);
            }

            ShippingOriginSetting? setting = null;
            if (!string.IsNullOrWhiteSpace(group.ShippingOriginId))
            {
                var originId = group.ShippingOriginId.Trim();
                if (!seenOriginIds.Add(originId))
                {
                    return Result<ShippingQuoteSummary>.Failure(
                        ApplicationErrors.ShippingQuote_DuplicateOriginInGroups,
                        ShippingQuoteErrorCodes.InvalidInput);
                }

                settingsByOriginId.TryGetValue(originId, out setting);
            }

            var groupResult = CalculateGroup(group, setting);
            if (!groupResult.IsSuccess)
            {
                return CopyFailure<ShippingQuoteSummary>(groupResult);
            }

            var quote = groupResult.Value;
            calculated.Add(quote);
            goodsNetTotal += quote.GoodsNetTotalInNoor;
            totalPackaging += quote.PackagingAmountInNoor;
            totalShipping += quote.ShippingAmountInNoor;
        }

        return Result<ShippingQuoteSummary>.Success(new ShippingQuoteSummary(
            calculated,
            goodsNetTotal,
            totalPackaging,
            totalShipping,
            goodsNetTotal + totalShipping));
    }

    private static Result<T> CopyFailure<T>(Result failed) => failed.Status switch
    {
        ResultStatus.Conflict => Result<T>.Conflict(failed.ErrorMessage!, failed.ErrorCode),
        ResultStatus.NotFound => Result<T>.NotFound(failed.ErrorMessage!, failed.ErrorCode),
        ResultStatus.Forbidden => Result<T>.Forbidden(failed.ErrorMessage!, failed.ErrorCode),
        _ => Result<T>.Failure(failed.ErrorMessage!, failed.ErrorCode)
    };

    private static ShippingGroupQuote CreateDigitalQuote(string groupKey, decimal goodsNetTotalInNoor) =>
        new(
            groupKey,
            null,
            IsPhysical: false,
            goodsNetTotalInNoor,
            PhysicalSubtotalAfterItemDiscountInNoor: 0m,
            IsFreeShipping: false,
            BaseShippingAmountInNoor: 0m,
            PackagingAmountInNoor: 0m,
            ShippingAmountInNoor: 0m,
            PayableTotalInNoor: goodsNetTotalInNoor,
            RuleLabel: ShippingQuoteLabels.Digital);

    private static Result<ShippingGroupQuote> CalculatePhysicalQuote(
        string groupKey,
        string? shippingOriginId,
        IReadOnlyList<CartFactsLine> items,
        decimal goodsNetTotalInNoor,
        ShippingOriginSetting? originSetting,
        PostexQuotePrice? postexPrice,
        decimal rialToNoorRate,
        string? fallbackReason)
    {
        if (string.IsNullOrWhiteSpace(shippingOriginId))
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_OriginIdRequired,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        var normalizedOriginId = shippingOriginId.Trim();
        if (originSetting is null)
        {
            return Result<ShippingGroupQuote>.Conflict(
                ApplicationErrors.ShippingQuote_OriginSettingMissing,
                ShippingQuoteErrorCodes.MissingOriginSetting);
        }

        var physicalSubtotalAfterItemDiscount = items
            .Where(item => item.Type == ProductItemType.Product)
            .Sum(item => (item.BasePriceInNoor * item.Quantity) - item.ItemDiscountInNoor);

        if (physicalSubtotalAfterItemDiscount < 0m)
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_NegativePhysicalSubtotal,
                ShippingQuoteErrorCodes.InvalidInput);
        }

        // قاعدهٔ D08 و D22: آستانهٔ رایگان در هر دو حالت Fixed و Postex پیش از محاسبهٔ حمل و بسته‌بندی اعمال می‌شود.
        if (originSetting.FreeShippingThresholdInNoor.HasValue)
        {
            var threshold = originSetting.FreeShippingThresholdInNoor.Value;
            if (!IsWholeNonNegativeNoor(threshold))
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_InvalidFreeThreshold,
                    ShippingQuoteErrorCodes.InvalidOriginSetting);
            }

            if (physicalSubtotalAfterItemDiscount >= threshold)
            {
                return Result<ShippingGroupQuote>.Success(new ShippingGroupQuote(
                    groupKey,
                    normalizedOriginId,
                    IsPhysical: true,
                    goodsNetTotalInNoor,
                    physicalSubtotalAfterItemDiscount,
                    IsFreeShipping: true,
                    BaseShippingAmountInNoor: 0m,
                    PackagingAmountInNoor: 0m,
                    ShippingAmountInNoor: 0m,
                    PayableTotalInNoor: goodsNetTotalInNoor,
                    RuleLabel: ShippingQuoteLabels.FreeShipping,
                    AppliedCostMode: originSetting.CostMode,
                    AppliedPackagingMode: originSetting.PackagingMode));
            }
        }

        if (fallbackReason is not null)
        {
            if (!IsFallbackEligibleError(fallbackReason))
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_BusinessRejected,
                    fallbackReason);
            }

            return CalculateFallbackQuote(
                groupKey,
                normalizedOriginId,
                goodsNetTotalInNoor,
                physicalSubtotalAfterItemDiscount,
                originSetting,
                fallbackReason);
        }

        decimal baseShipping;
        decimal packaging;
        decimal totalShipping;
        string ruleLabel;
        long? estimatedCarrierCostIrr = null;
        var needsPostexPackaging = originSetting.PackagingMode == ShippingPackagingMode.Postex;

        if (originSetting.CostMode == ShippingCostMode.Postex)
        {
            if (postexPrice is null)
            {
                return Result<ShippingGroupQuote>.Conflict(
                    ApplicationErrors.ShippingQuote_PostexQuoteRequired,
                    ShippingQuoteErrorCodes.PostexQuoteRequired);
            }

            if (rialToNoorRate <= 0m
                || postexPrice.TotalCostIrr < 0
                || postexPrice.PackagingCostIrr < 0
                || (needsPostexPackaging && postexPrice.TotalCostIrr < postexPrice.PackagingCostIrr))
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_InvalidRate,
                    ShippingQuoteErrorCodes.InvalidOriginSetting);
            }

            var totalOnlineInNoor = Math.Ceiling(postexPrice.TotalCostIrr / rialToNoorRate);
            estimatedCarrierCostIrr = postexPrice.TotalCostIrr;
            ruleLabel = ShippingQuoteLabels.PostexShipping;

            if (needsPostexPackaging)
            {
                // طبق قرارداد I19، در حالت Postex+Postex قیمت کل یک‌بار گرد می‌شود و بسته‌بندی از همان کل تفکیک می‌شود.
                packaging = Math.Ceiling(postexPrice.PackagingCostIrr / rialToNoorRate);
                baseShipping = totalOnlineInNoor - packaging;
                totalShipping = totalOnlineInNoor;
            }
            else if (originSetting.PackagingMode == ShippingPackagingMode.Manual
                && IsWholeNonNegativeNoor(originSetting.PackagingAmountInNoor))
            {
                baseShipping = totalOnlineInNoor;
                packaging = originSetting.PackagingAmountInNoor;
                totalShipping = baseShipping + packaging;
            }
            else
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_InvalidPackagingSetting,
                    ShippingQuoteErrorCodes.InvalidOriginSetting);
            }
        }
        else if (originSetting.CostMode == ShippingCostMode.Fixed)
        {
            if (!originSetting.FixedAmountInNoor.HasValue || !IsWholeNonNegativeNoor(originSetting.FixedAmountInNoor.Value))
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_InvalidFixedAmount,
                    ShippingQuoteErrorCodes.InvalidOriginSetting);
            }

            baseShipping = originSetting.FixedAmountInNoor.Value;
            ruleLabel = ShippingQuoteLabels.FixedShipping;

            if (needsPostexPackaging)
            {
                if (postexPrice is null)
                {
                    return Result<ShippingGroupQuote>.Conflict(
                        ApplicationErrors.ShippingQuote_PostexPackagingQuoteRequired,
                        ShippingQuoteErrorCodes.PostexPackagingQuoteRequired);
                }

                if (rialToNoorRate <= 0m || postexPrice.PackagingCostIrr < 0)
                {
                    return Result<ShippingGroupQuote>.Failure(
                        ApplicationErrors.ShippingQuote_InvalidRate,
                        ShippingQuoteErrorCodes.InvalidOriginSetting);
                }

                packaging = Math.Ceiling(postexPrice.PackagingCostIrr / rialToNoorRate);
                estimatedCarrierCostIrr = postexPrice.TotalCostIrr;
            }
            else if (originSetting.PackagingMode == ShippingPackagingMode.Manual
                && IsWholeNonNegativeNoor(originSetting.PackagingAmountInNoor))
            {
                packaging = originSetting.PackagingAmountInNoor;
            }
            else
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_InvalidPackagingSetting,
                    ShippingQuoteErrorCodes.InvalidOriginSetting);
            }

            totalShipping = baseShipping + packaging;
        }
        else
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_InvalidCostMode,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        return Result<ShippingGroupQuote>.Success(new ShippingGroupQuote(
            groupKey,
            normalizedOriginId,
            IsPhysical: true,
            goodsNetTotalInNoor,
            physicalSubtotalAfterItemDiscount,
            IsFreeShipping: false,
            BaseShippingAmountInNoor: baseShipping,
            PackagingAmountInNoor: packaging,
            ShippingAmountInNoor: totalShipping,
            PayableTotalInNoor: goodsNetTotalInNoor + totalShipping,
            RuleLabel: ruleLabel,
            EstimatedCarrierCostIrr: estimatedCarrierCostIrr,
            UsedFallback: false,
            FallbackReason: null,
            AppliedCostMode: originSetting.CostMode,
            AppliedPackagingMode: originSetting.PackagingMode));
    }

    private static Result<ShippingGroupQuote> CalculateFallbackQuote(
        string groupKey,
        string normalizedOriginId,
        decimal goodsNetTotalInNoor,
        decimal physicalSubtotalAfterItemDiscount,
        ShippingOriginSetting originSetting,
        string fallbackReason)
    {
        decimal baseShipping;
        if (originSetting.CostMode == ShippingCostMode.Postex)
        {
            if (!originSetting.FixedAmountInNoor.HasValue
                || !IsWholeNonNegativeNoor(originSetting.FixedAmountInNoor.Value)
                || originSetting.FixedAmountInNoor.Value <= 0m)
            {
                return Result<ShippingGroupQuote>.Conflict(
                    ApplicationErrors.ShippingQuote_FallbackUnavailable,
                    ShippingQuoteErrorCodes.FallbackUnavailable);
            }

            baseShipping = originSetting.FixedAmountInNoor.Value;
        }
        else if (originSetting.CostMode == ShippingCostMode.Fixed)
        {
            if (!originSetting.FixedAmountInNoor.HasValue
                || !IsWholeNonNegativeNoor(originSetting.FixedAmountInNoor.Value))
            {
                return Result<ShippingGroupQuote>.Failure(
                    ApplicationErrors.ShippingQuote_InvalidFixedAmount,
                    ShippingQuoteErrorCodes.InvalidOriginSetting);
            }

            baseShipping = originSetting.FixedAmountInNoor.Value;
        }
        else
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_InvalidCostMode,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        if (!IsWholeNonNegativeNoor(originSetting.PackagingAmountInNoor))
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_InvalidPackagingSetting,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        var packaging = originSetting.PackagingAmountInNoor;
        var totalShipping = baseShipping + packaging;

        return Result<ShippingGroupQuote>.Success(new ShippingGroupQuote(
            groupKey,
            normalizedOriginId,
            IsPhysical: true,
            goodsNetTotalInNoor,
            physicalSubtotalAfterItemDiscount,
            IsFreeShipping: false,
            BaseShippingAmountInNoor: baseShipping,
            PackagingAmountInNoor: packaging,
            ShippingAmountInNoor: totalShipping,
            PayableTotalInNoor: goodsNetTotalInNoor + totalShipping,
            RuleLabel: ShippingQuoteLabels.FallbackShipping,
            EstimatedCarrierCostIrr: null,
            UsedFallback: true,
            FallbackReason: fallbackReason,
            AppliedCostMode: ShippingCostMode.Fixed,
            AppliedPackagingMode: ShippingPackagingMode.Manual));
    }

    private static bool ValidateLines(IReadOnlyList<CartFactsLine> lines, out string? error)
    {
        foreach (var line in lines)
        {
            if (line is null || string.IsNullOrWhiteSpace(line.ExternalId) || line.Quantity < 1)
            {
                error = ApplicationErrors.ShippingQuote_InvalidLine;
                return false;
            }

            if (!IsWholeNonNegativeNoor(line.BasePriceInNoor)
                || !IsWholeNonNegativeNoor(line.ItemDiscountInNoor)
                || !IsWholeNonNegativeNoor(line.CouponDiscountInNoor)
                || !IsWholeNonNegativeNoor(line.NetAmountInNoor))
            {
                error = ApplicationErrors.ShippingQuote_InvalidLineAmount;
                return false;
            }

            decimal lineGross;
            try
            {
                lineGross = checked(line.BasePriceInNoor * line.Quantity);
            }
            catch (OverflowException)
            {
                error = ApplicationErrors.ShippingQuote_InvalidLineAmount;
                return false;
            }

            if (!IsWholeNonNegativeNoor(lineGross))
            {
                error = ApplicationErrors.ShippingQuote_InvalidLineAmount;
                return false;
            }

            var expectedNet = lineGross - line.ItemDiscountInNoor - line.CouponDiscountInNoor;
            if (expectedNet != line.NetAmountInNoor)
            {
                error = ApplicationErrors.ShippingQuote_LineNetMismatch;
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool ValidateGoodsTotals(
        IReadOnlyList<CartFactsLine> lines,
        CartFactsGoodsTotals? totals,
        out string? error)
    {
        if (totals is null
            || !IsWholeNonNegativeNoor(totals.OriginalTotalInNoor)
            || !IsWholeNonNegativeNoor(totals.ItemDiscountInNoor)
            || !IsWholeNonNegativeNoor(totals.CouponDiscountInNoor)
            || !IsWholeNonNegativeNoor(totals.GoodsSubtotalAfterItemDiscountInNoor)
            || !IsWholeNonNegativeNoor(totals.NetTotalInNoor))
        {
            error = ApplicationErrors.ShippingQuote_InvalidGoodsTotals;
            return false;
        }

        var original = lines.Sum(x => x.BasePriceInNoor * x.Quantity);
        var itemDiscount = lines.Sum(x => x.ItemDiscountInNoor);
        var couponDiscount = lines.Sum(x => x.CouponDiscountInNoor);
        var subtotalAfterItemDiscount = original - itemDiscount;
        var netTotal = subtotalAfterItemDiscount - couponDiscount;

        if (totals.OriginalTotalInNoor != original
            || totals.ItemDiscountInNoor != itemDiscount
            || totals.CouponDiscountInNoor != couponDiscount
            || totals.GoodsSubtotalAfterItemDiscountInNoor != subtotalAfterItemDiscount
            || totals.NetTotalInNoor != netTotal)
        {
            error = ApplicationErrors.ShippingQuote_GoodsTotalsMismatch;
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsWholeNonNegativeNoor(decimal value) =>
        value >= 0m
        && value <= ShippingOriginSetting.MaxWholeNoorAmount
        && decimal.Truncate(value) == value;
}
