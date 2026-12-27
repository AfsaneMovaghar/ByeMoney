using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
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
}

public static class ShippingQuoteLabels
{
    public const string Digital = "بدون هزینه ارسال (کالای دیجیتال)";
    public const string FreeShipping = "ارسال رایگان";
    public const string FixedShipping = "هزینه ارسال ثابت";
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
    string RuleLabel);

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
    /// محاسبهٔ مستقل هزینهٔ ارسال برای یک گروه خام I19 (پیش‌نمایش یا گروهی).
    /// </summary>
    public static Result<ShippingGroupQuote> CalculateGroup(
        CartFactsGroup group,
        ShippingOriginSetting? originSetting)
    {
        if (group is null || string.IsNullOrWhiteSpace(group.GroupKey) || group.Items is null || group.Items.Count == 0)
        {
            return Result<ShippingGroupQuote>.Failure(
                "اطلاعات گروه ارسال معتبر نیست.",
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

        var hasPhysicalItems = group.Items.Any(item => item.Type == ProductItemType.Product);
        if (!hasPhysicalItems)
        {
            if (group.ShippingOriginId is not null)
            {
                return Result<ShippingGroupQuote>.Failure(
                    "گروه دیجیتال نباید شناسهٔ مبدأ ارسال داشته باشد.",
                    ShippingQuoteErrorCodes.InvalidInput);
            }

            return Result<ShippingGroupQuote>.Success(
                CreateDigitalQuote(group.GroupKey, group.Totals.NetTotalInNoor));
        }

        if (group.Items.Any(item => item.Type != ProductItemType.Product))
        {
            return Result<ShippingGroupQuote>.Failure(
                "گروه فیزیکی در ساختار گروهی نباید شامل قلم دیجیتال باشد.",
                ShippingQuoteErrorCodes.InvalidInput);
        }

        return CalculatePhysicalQuote(
            group.GroupKey,
            group.ShippingOriginId,
            group.Items,
            group.Totals.NetTotalInNoor,
            originSetting);
    }

    /// <summary>
    /// محاسبهٔ هزینهٔ ارسال برای پاسخ تک‌سبد <c>carts/facts/prepare</c> (از جمله سبد مختلط).
    /// آستانهٔ ارسال رایگان فقط از ردیف‌های فیزیکی پس از تخفیف کالا و پیش از کوپن محاسبه می‌شود.
    /// </summary>
    public static Result<ShippingGroupQuote> CalculateSinglePrepare(
        CartFactsPrepareResponse response,
        ShippingOriginSetting? originSetting)
    {
        if (response is null || response.Items is null || response.Items.Count == 0)
        {
            return Result<ShippingGroupQuote>.Failure(
                "اطلاعات سبد برای محاسبهٔ ارسال معتبر نیست.",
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
                    "سبد دیجیتال نباید شناسهٔ مبدأ ارسال داشته باشد.",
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
            originSetting);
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
                "فهرست گروه‌ها برای محاسبهٔ ارسال معتبر نیست.",
                ShippingQuoteErrorCodes.InvalidInput);
        }

        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var calculated = new List<ShippingGroupQuote>(groups.Count);
        decimal goodsNetTotal = 0m;
        decimal totalPackaging = 0m;
        decimal totalShipping = 0m;

        foreach (var group in groups)
        {
            if (group is null || string.IsNullOrWhiteSpace(group.GroupKey) || !seenKeys.Add(group.GroupKey))
            {
                return Result<ShippingQuoteSummary>.Failure(
                    "شناسهٔ گروه‌های ارسال نامعتبر یا تکراری است.",
                    ShippingQuoteErrorCodes.InvalidInput);
            }

            ShippingOriginSetting? setting = null;
            if (!string.IsNullOrWhiteSpace(group.ShippingOriginId))
            {
                settingsByOriginId.TryGetValue(group.ShippingOriginId.Trim(), out setting);
            }

            var groupResult = CalculateGroup(group, setting);
            if (!groupResult.IsSuccess)
            {
                return Result<ShippingQuoteSummary>.Failure(groupResult.ErrorMessage!, groupResult.ErrorCode);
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
        ShippingOriginSetting? originSetting)
    {
        if (string.IsNullOrWhiteSpace(shippingOriginId))
        {
            return Result<ShippingGroupQuote>.Failure(
                "شناسهٔ مبدأ ارسال برای اقلام فیزیکی الزامی است.",
                ShippingQuoteErrorCodes.InvalidInput);
        }

        var normalizedOriginId = shippingOriginId.Trim();
        if (originSetting is null)
        {
            return Result<ShippingGroupQuote>.Conflict(
                "تنظیمات ارسال برای این مبدأ ثبت نشده است.",
                ShippingQuoteErrorCodes.MissingOriginSetting);
        }

        var physicalSubtotalAfterItemDiscount = items
            .Where(item => item.Type == ProductItemType.Product)
            .Sum(item => (item.BasePriceInNoor * item.Quantity) - item.ItemDiscountInNoor);

        if (physicalSubtotalAfterItemDiscount < 0m)
        {
            return Result<ShippingGroupQuote>.Failure(
                "جمع اقلام فیزیکی پس از تخفیف کالا نمی‌تواند منفی باشد.",
                ShippingQuoteErrorCodes.InvalidInput);
        }

        // قاعدهٔ D08 و D22: آستانهٔ رایگان در هر دو حالت Fixed و Postex پیش از محاسبهٔ حمل و بسته‌بندی اعمال می‌شود.
        if (originSetting.FreeShippingThresholdInNoor.HasValue)
        {
            var threshold = originSetting.FreeShippingThresholdInNoor.Value;
            if (!IsWholeNonNegativeNoor(threshold))
            {
                return Result<ShippingGroupQuote>.Failure(
                    "آستانهٔ ارسال رایگان مبدأ معتبر نیست.",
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
                    RuleLabel: ShippingQuoteLabels.FreeShipping));
            }
        }

        if (originSetting.CostMode == ShippingCostMode.Postex)
        {
            return Result<ShippingGroupQuote>.Conflict(
                "محاسبهٔ آنلاین ارسال پستکس هنوز به این موتور متصل نشده است.",
                ShippingQuoteErrorCodes.PostexQuoteRequired);
        }

        if (originSetting.CostMode != ShippingCostMode.Fixed)
        {
            return Result<ShippingGroupQuote>.Failure(
                "روش محاسبهٔ هزینهٔ ارسال مبدأ معتبر نیست.",
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        if (!originSetting.FixedAmountInNoor.HasValue || !IsWholeNonNegativeNoor(originSetting.FixedAmountInNoor.Value))
        {
            return Result<ShippingGroupQuote>.Failure(
                "مبلغ ثابت ارسال برای این مبدأ معتبر نیست.",
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        if (originSetting.PackagingMode == ShippingPackagingMode.Postex)
        {
            return Result<ShippingGroupQuote>.Conflict(
                "محاسبهٔ آنلاین هزینهٔ بسته‌بندی پستکس هنوز به این موتور متصل نشده است.",
                ShippingQuoteErrorCodes.PostexPackagingQuoteRequired);
        }

        if (originSetting.PackagingMode != ShippingPackagingMode.Manual
            || !IsWholeNonNegativeNoor(originSetting.PackagingAmountInNoor))
        {
            return Result<ShippingGroupQuote>.Failure(
                "تنظیمات بسته‌بندی مبدأ معتبر نیست.",
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        var baseShipping = originSetting.FixedAmountInNoor.Value;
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
            RuleLabel: ShippingQuoteLabels.FixedShipping));
    }

    private static bool ValidateLines(IReadOnlyList<CartFactsLine> lines, out string? error)
    {
        foreach (var line in lines)
        {
            if (line is null || string.IsNullOrWhiteSpace(line.ExternalId) || line.Quantity < 1)
            {
                error = "ردیف سبد برای محاسبهٔ ارسال معتبر نیست.";
                return false;
            }

            if (!IsWholeNonNegativeNoor(line.BasePriceInNoor)
                || !IsWholeNonNegativeNoor(line.ItemDiscountInNoor)
                || !IsWholeNonNegativeNoor(line.CouponDiscountInNoor)
                || !IsWholeNonNegativeNoor(line.NetAmountInNoor))
            {
                error = "مبالغ ردیف باید نور صحیح و غیرمنفی باشند.";
                return false;
            }

            var expectedNet = (line.BasePriceInNoor * line.Quantity)
                - line.ItemDiscountInNoor
                - line.CouponDiscountInNoor;
            if (expectedNet != line.NetAmountInNoor)
            {
                error = "جمع خالص ردیف با قیمت پایه و تخفیف‌ها سازگار نیست.";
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
            error = "جمع خام اقلام برای محاسبهٔ ارسال معتبر نیست.";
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
            error = "جمع خام گروه با مجموع ردیف‌ها هم‌خوان نیست.";
            return false;
        }

        error = null;
        return true;
    }

    private static bool IsWholeNonNegativeNoor(decimal value) =>
        value >= 0m && decimal.Truncate(value) == value;
}
