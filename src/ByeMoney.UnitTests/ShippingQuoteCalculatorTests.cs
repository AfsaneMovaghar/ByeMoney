using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Common;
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

    private static CartFactsLine ChapterLine(
        string id,
        string parentId,
        decimal basePrice,
        decimal itemDiscount = 0m,
        decimal couponDiscount = 0m) =>
        new(
            ProductItemType.CourseChapter,
            id,
            parentId,
            "فصل",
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
    public void CalculateGroup_DigitalCourseAndChapter_HaveZeroShippingAndPackagingWithoutSetting()
    {
        var group = GroupFor(
            "digital",
            null,
            CourseLine("c-1", 100m, couponDiscount: 20m),
            ChapterLine("ch-1", "c-2", 50m, itemDiscount: 10m));

        var result = ShippingQuoteCalculator.CalculateGroup(group, originSetting: null);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsPhysical);
        Assert.Equal(0m, result.Value.ShippingAmountInNoor);
        Assert.Equal(0m, result.Value.PackagingAmountInNoor);
        Assert.Equal(120m, result.Value.PayableTotalInNoor);
        Assert.Equal(ShippingQuoteLabels.Digital, result.Value.RuleLabel);
    }

    [Fact]
    public void CalculateGroups_IndependentOrigins_FreeShippingAppliesOnlyToQualifyingGroup()
    {
        var digital = GroupFor("digital", null, CourseLine("c-1", 50m));
        var originA = GroupFor("origin:a", "a", ProductLine("p-a", 2, 60m, itemDiscount: 20m, couponDiscount: 40m));
        var originB = GroupFor("origin:b", "b", ProductLine("p-b", 1, 80m, itemDiscount: 10m));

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
    public void CalculateSinglePrepare_MixedCart_ExcludesDigitalAndCouponFromFreeShippingThreshold()
    {
        var course = CourseLine("c-1", 500m);
        var product = ProductLine("p-1", 1, 80m, couponDiscount: 10m);
        var totals = TotalsFor(course, product);
        var prepare = new CartFactsPrepareResponse(
            CartFactsContracts.SingleContractVersion,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "user-1",
            CartFactsContracts.StateReserved,
            DateTime.UtcNow.AddMinutes(30),
            "SAVE10",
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
        Assert.Equal(600m, result.Value.PayableTotalInNoor);
    }

    [Fact]
    public void CalculateSinglePrepare_DigitalCart_HasZeroShipping()
    {
        var course = CourseLine("c-1", 200m, couponDiscount: 50m);
        var prepare = new CartFactsPrepareResponse(
            CartFactsContracts.SingleContractVersion,
            Guid.NewGuid(),
            Guid.NewGuid(),
            "user-1",
            CartFactsContracts.StateReserved,
            DateTime.UtcNow.AddMinutes(30),
            "SAVE50",
            null,
            null,
            null,
            null,
            null,
            [course],
            TotalsFor(course));

        var result = ShippingQuoteCalculator.CalculateSinglePrepare(prepare, originSetting: null);

        Assert.True(result.IsSuccess);
        Assert.False(result.Value.IsPhysical);
        Assert.Equal(0m, result.Value.ShippingAmountInNoor);
        Assert.Equal(150m, result.Value.PayableTotalInNoor);
    }

    [Fact]
    public void CalculateSinglePrepare_PhysicalMissingOriginId_ReturnsInvalidInput()
    {
        var product = ProductLine("p-1", 1, 80m);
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
            null,
            null,
            [product],
            TotalsFor(product));

        var result = ShippingQuoteCalculator.CalculateSinglePrepare(prepare, CreateSetting());

        Assert.False(result.IsSuccess);
        Assert.Equal(ResultStatus.Failure, result.Status);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_FixedZeroAndThresholdZero_BehaveExplicitly()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 10m));

        var fixedZero = ShippingQuoteCalculator.CalculateGroup(
            group,
            CreateSetting(fixedAmount: 0m, freeThreshold: null, packagingAmount: 5m));
        Assert.True(fixedZero.IsSuccess);
        Assert.False(fixedZero.Value.IsFreeShipping);
        Assert.Equal(0m, fixedZero.Value.BaseShippingAmountInNoor);
        Assert.Equal(5m, fixedZero.Value.PackagingAmountInNoor);
        Assert.Equal(5m, fixedZero.Value.ShippingAmountInNoor);

        var thresholdZero = ShippingQuoteCalculator.CalculateGroup(
            group,
            CreateSetting(fixedAmount: 30m, freeThreshold: 0m, packagingAmount: 5m));
        Assert.True(thresholdZero.IsSuccess);
        Assert.True(thresholdZero.Value.IsFreeShipping);
        Assert.Equal(0m, thresholdZero.Value.ShippingAmountInNoor);
        Assert.Equal(0m, thresholdZero.Value.PackagingAmountInNoor);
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
    public void CalculateGroup_PostexModeBelowThreshold_ReturnsConflictPostexQuoteRequired()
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
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(ShippingQuoteErrorCodes.PostexQuoteRequired, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroups_PreservesConflictStatusFromGroup()
    {
        var originA = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));
        var originB = GroupFor("origin:b", "b", ProductLine("p-b", 1, 50m));
        var settings = new Dictionary<string, ShippingOriginSetting>(StringComparer.Ordinal)
        {
            ["a"] = CreateSetting(fixedAmount: 20m, freeThreshold: 100m, packagingAmount: 5m),
            ["b"] = CreateSetting(costMode: ShippingCostMode.Postex, fixedAmount: null, freeThreshold: 100m)
        };

        var result = ShippingQuoteCalculator.CalculateGroups([originA, originB], settings);

        Assert.False(result.IsSuccess);
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(ShippingQuoteErrorCodes.PostexQuoteRequired, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_FixedModeWithPostexPackagingBelowThreshold_ReturnsConflictPackagingQuoteRequired()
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
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(ShippingQuoteErrorCodes.PostexPackagingQuoteRequired, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_MissingOriginSetting_ReturnsConflict()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));

        var result = ShippingQuoteCalculator.CalculateGroup(group, originSetting: null);

        Assert.False(result.IsSuccess);
        Assert.Equal(ResultStatus.Conflict, result.Status);
        Assert.Equal(ShippingQuoteErrorCodes.MissingOriginSetting, result.ErrorCode);
    }

    [Fact]
    public void CalculateGroups_DuplicateOrMismatchedGroupKeyAndDuplicateOrigin_ReturnInvalidInput()
    {
        var groupA = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));
        var mismatched = GroupFor("origin:wrong", "a", ProductLine("p-a", 1, 50m));
        var settings = new Dictionary<string, ShippingOriginSetting>(StringComparer.Ordinal)
        {
            ["a"] = CreateSetting()
        };

        var dupKey = ShippingQuoteCalculator.CalculateGroups([groupA, groupA], settings);
        Assert.False(dupKey.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, dupKey.ErrorCode);

        var dupOrigin = ShippingQuoteCalculator.CalculateGroups([groupA, mismatched], settings);
        Assert.False(dupOrigin.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, dupOrigin.ErrorCode);

        var mismatchOnly = ShippingQuoteCalculator.CalculateGroup(mismatched, CreateSetting());
        Assert.False(mismatchOnly.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, mismatchOnly.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_InvalidLineInvariantAndExceedingMaxNoor_ReturnInvalidInput()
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

        var brokenResult = ShippingQuoteCalculator.CalculateGroup(group, CreateSetting());
        Assert.False(brokenResult.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, brokenResult.ErrorCode);

        var hugeAmount = ShippingOriginSetting.MaxWholeNoorAmount + 1m;
        var hugeLine = new CartFactsLine(
            ProductItemType.Product,
            "p-1",
            null,
            "کالا",
            1,
            hugeAmount,
            0m,
            0m,
            hugeAmount);
        var hugeGroup = new CartFactsGroup(
            "origin:a",
            null,
            "a",
            "انبار",
            [hugeLine],
            new CartFactsGoodsTotals(hugeAmount, 0m, 0m, hugeAmount, hugeAmount));

        var hugeResult = ShippingQuoteCalculator.CalculateGroup(hugeGroup, CreateSetting());
        Assert.False(hugeResult.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidInput, hugeResult.ErrorCode);
    }

    [Fact]
    public void CalculateGroup_PostexWithOnlinePackaging_RoundsTotalOncePerI19()
    {
        var group = GroupFor("origin:a", "a", ProductLine("p-a", 1, 50m));
        var setting = CreateSetting(
            costMode: ShippingCostMode.Postex,
            fixedAmount: null,
            freeThreshold: 100m,
            packagingMode: ShippingPackagingMode.Postex,
            packagingAmount: 0m);

        // ceil(105/10) = 11 (نه ceil(84/10)+ceil(21/10) = 12)
        var result = ShippingQuoteCalculator.CalculateGroup(
            group,
            setting,
            new ByeMoney.Application.Modules.Purchases.Carts.Interfaces.PostexQuotePrice(105, 21),
            10m);

        Assert.True(result.IsSuccess);
        Assert.Equal(11m, result.Value.ShippingAmountInNoor);
        Assert.Equal(3m, result.Value.PackagingAmountInNoor);
        Assert.Equal(8m, result.Value.BaseShippingAmountInNoor);
        Assert.Equal(105L, result.Value.EstimatedCarrierCostIrr);
    }
}
