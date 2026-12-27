using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.UnitTests;

public sealed class ShippingQuoteCalculatorTests
{
    private static ShippingOriginSetting CreateSetting(
        ShippingCostMode costMode = ShippingCostMode.Fixed,
        decimal? fixedAmount = 25m,
        decimal? freeThreshold = null,
        ShippingPackagingMode packagingMode = ShippingPackagingMode.Manual,
        decimal packagingAmount = 5m) =>
        ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            costMode,
            fixedAmount,
            packagingMode,
            ShippingCollectionType.CourierDropOff,
            "IRPOST",
            "EXPRESS",
            freeThreshold,
            packagingAmount);

    private static CartFactsLine CourseLine(
        string id,
        decimal basePrice,
        decimal itemDiscount = 0m,
        decimal couponDiscount = 0m) =>
        new(
            ProductItemType.Course,
            id,
            null,
            "دوره",
            1,
            basePrice,
            itemDiscount,
            couponDiscount,
            basePrice - itemDiscount - couponDiscount);

    private static CartFactsLine ProductLine(
        string id,
        int quantity,
        decimal basePrice,
        decimal itemDiscount = 0m,
        decimal couponDiscount = 0m) =>
        new(
            ProductItemType.Product,
            id,
            null,
            "کالا",
            quantity,
            basePrice,
            itemDiscount,
            couponDiscount,
            (basePrice * quantity) - itemDiscount - couponDiscount,
            Parcel: new CartFactsParcel(500, 20, 15, 10, false, 4));

    private static CartFactsGoodsTotals TotalsFor(params CartFactsLine[] lines)
    {
        var original = lines.Sum(x => x.BasePriceInNoor * x.Quantity);
        var itemDiscount = lines.Sum(x => x.ItemDiscountInNoor);
        var couponDiscount = lines.Sum(x => x.CouponDiscountInNoor);
        var afterItem = original - itemDiscount;
        return new CartFactsGoodsTotals(original, itemDiscount, couponDiscount, afterItem, afterItem - couponDiscount);
    }

    private static CartFactsGroup GroupFor(string key, string? originId, params CartFactsLine[] lines) =>
        new(key, null, originId, originId is null ? null : $"انبار {originId}", lines, TotalsFor(lines));

    [Fact]
    public void CalculateGroup_Digital_HasZeroShippingAndPackagingWithoutSetting()
    {
        var group = GroupFor("digital", null, CourseLine("c-1", 100m, couponDiscount: 20m));

        var result = ShippingQuoteCalculator.CalculateGroup(group, originSetting: null);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsPhysical);
        Assert.Equal(0m, result.Value.ShippingAmountInNoor);
        Assert.Equal(0m, result.Value.PackagingAmountInNoor);
        Assert.Equal(80m, result.Value.PayableTotalInNoor);
        Assert.Equal(ShippingQuoteLabels.Digital, result.Value.RuleLabel);
    }

    [Fact]
    public void CalculateGroups_IndependentOrigins_FreeShippingAppliesOnlyToQualifyingGroup()
    {
        var digital = GroupFor("digital", null, CourseLine("c-1", 50m));
        var originA = GroupFor("origin:a", "a", ProductLine("p-a", 2, 60m, itemDiscount: 20m, couponDiscount: 40m));
        var originB = GroupFor("origin:b", "b", ProductLine("p-b", 1, 80m, itemDiscount: 10m));

        // برای مبدأ A: (2*60)-20 = 100 که با وجود کوپن 40تایی به آستانهٔ 100 می‌رسد.
        // برای مبدأ B: 80-10 = 70 که به آستانهٔ 100 نمی‌رسد.
        var settings = new Dictionary<string, ShippingOriginSetting>(StringComparer.Ordinal)
        {
            ["a"] = CreateSetting(fixedAmount: 20m, freeThreshold: 100m, packagingAmount: 7m),
            ["b"] = CreateSetting(fixedAmount: 30m, freeThreshold: 100m, packagingAmount: 5m)
        };

        var result = ShippingQuoteCalculator.CalculateGroups([digital, originA, originB], settings);

        Assert.True(result.IsSuccess);
        Assert.Equal(0m, result.Value.Groups[0].ShippingAmountInNoor);

        Assert.True(result.Value.Groups[1].IsFreeShipping);
        Assert.Equal(100m, result.Value.Groups[1].PhysicalSubtotalAfterItemDiscountInNoor);
        Assert.Equal(0m, result.Value.Groups[1].BaseShippingAmountInNoor);
        Assert.Equal(0m, result.Value.Groups[1].PackagingAmountInNoor);
        Assert.Equal(0m, result.Value.Groups[1].ShippingAmountInNoor);
        Assert.Equal(60m, result.Value.Groups[1].PayableTotalInNoor);

        Assert.False(result.Value.Groups[2].IsFreeShipping);
        Assert.Equal(70m, result.Value.Groups[2].PhysicalSubtotalAfterItemDiscountInNoor);
        Assert.Equal(30m, result.Value.Groups[2].BaseShippingAmountInNoor);
        Assert.Equal(5m, result.Value.Groups[2].PackagingAmountInNoor);
        Assert.Equal(35m, result.Value.Groups[2].ShippingAmountInNoor);
        Assert.Equal(105m, result.Value.Groups[2].PayableTotalInNoor);

        Assert.Equal(180m, result.Value.GoodsNetTotalInNoor);
        Assert.Equal(5m, result.Value.TotalPackagingAmountInNoor);
        Assert.Equal(35m, result.Value.TotalShippingAmountInNoor);
        Assert.Equal(215m, result.Value.PayableTotalInNoor);
    }

    [Fact]
    public void CalculateSinglePrepare_MixedCart_ExcludesDigitalFromFreeShippingThreshold()
    {
        var course = CourseLine("c-1", 500m);
        var product = ProductLine("p-1", 1, 80m);
        var totals = TotalsFor(course, product);
        var prepare = new CartFactsPrepareResponse(
            CartFactsContracts.SingleContractVersion,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "user-1",
            CartFactsContracts.StateReserved,
            DateTime.UtcNow.AddMinutes(30),
            null,
            "v1",
            new ShippingAddress("v1", "استان", "شهر", null, "نشانی", "گیرنده", "09120000000", "city-1"),
            "1024",
            "tabriz",
            "انبار تبریز",
            [course, product],
            totals);

        var setting = CreateSetting(fixedAmount: 25m, freeThreshold: 100m, packagingAmount: 5m);
        var result = ShippingQuoteCalculator.CalculateSinglePrepare(prepare, setting);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsFreeShipping);
        Assert.Equal(80m, result.Value.PhysicalSubtotalAfterItemDiscountInNoor);
        Assert.Equal(30m, result.Value.ShippingAmountInNoor);
        Assert.Equal(610m, result.Value.PayableTotalInNoor);
    }

    [Fact]
    public void CalculateGroup_PostexModeAboveThreshold_ReturnsFreeShippingWithoutCallingCarrier()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 150m));
        var setting = CreateSetting(
            costMode: ShippingCostMode.Postex,
            fixedAmount: null,
            freeThreshold: 100m,
            packagingMode: ShippingPackagingMode.Postex,
            packagingAmount: 0m);

        var result = ShippingQuoteCalculator.CalculateGroup(group, setting);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.IsFreeShipping);
        Assert.Equal(0m, result.Value.ShippingAmountInNoor);
    }

    [Fact]
    public void CalculateGroup_PostexModeBelowThreshold_ReturnsPostexQuoteRequired()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));
        var setting = CreateSetting(
            costMode: ShippingCostMode.Postex,
            fixedAmount: null,
            freeThreshold: 100m,
            packagingMode: ShippingPackagingMode.Manual,
            packagingAmount: 5m);

        var result = ShippingQuoteCalculator.CalculateGroup(group, setting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.PostexQuoteRequired, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_FixedModeWithPostexPackagingBelowThreshold_ReturnsPackagingQuoteRequired()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));
        var setting = CreateSetting(
            costMode: ShippingCostMode.Fixed,
            fixedAmount: 20m,
            freeThreshold: 100m,
            packagingMode: ShippingPackagingMode.Postex,
            packagingAmount: 5m);

        var result = ShippingQuoteCalculator.CalculateGroup(group, setting);

        Assert.False(result.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.PostexPackagingQuoteRequired, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_MissingOriginSetting_ReturnsConflict()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));

        var result = ShippingQuoteCalculator.CalculateGroup(group, originSetting: null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.MissingOriginSetting, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_InvalidLineInvariant_ReturnsInvalidInput()
    {
        var brokenLine = new CartFactsLine(
            ProductItemType.Product,
            "p-1",
            null,
            "کالا",
            1,
            100m,
            10m,
            5m,
            90m);
        var group = new CartFactsGroup(
            "origin:a",
            null,
            "a",
            "انبار",
            [brokenLine],
            new CartFactsGoodsTotals(100m, 10m, 5m, 90m, 85m));

        var result = ShippingQuoteCalculator.CalculateGroup(group, CreateSetting());

        Assert.False(result.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, result.ErrorCode);
    }
}
