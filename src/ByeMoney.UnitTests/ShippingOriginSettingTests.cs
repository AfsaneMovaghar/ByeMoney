using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Resources;
using FluentAssertions;

namespace ByeMoney.UnitTests;

public sealed class ShippingOriginSettingTests
{
    [Fact]
    public void Create_WithValidFixedConfiguration_PersistsAllValuesAndAllowsZeroAmounts()
    {
        var originId = ShippingOriginId.New();

        var setting = ShippingOriginSetting.Create(
            shippingOriginId: originId,
            costMode: ShippingCostMode.Fixed,
            fixedAmountInNoor: 0m,
            packagingMode: ShippingPackagingMode.Manual,
            collectionType: ShippingCollectionType.CourierDropOff,
            courierCode: " ir_post ",
            serviceType: " express ",
            freeShippingThresholdInNoor: 0m,
            packagingAmountInNoor: 0m);

        setting.Id.Should().Be(originId);
        setting.CostMode.Should().Be(ShippingCostMode.Fixed);
        setting.FixedAmountInNoor.Should().Be(0m);
        setting.FreeShippingThresholdInNoor.Should().Be(0m);
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Manual);
        setting.PackagingAmountInNoor.Should().Be(0m);
        setting.CollectionType.Should().Be(ShippingCollectionType.CourierDropOff);
        setting.CourierCode.Should().Be("IR_POST");
        setting.ServiceType.Should().Be("EXPRESS");
        setting.CreatedAtUtc.Should().BeCloseTo(DateTime.UtcNow, TimeSpan.FromSeconds(5));
        setting.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void Create_WithPostexAndNullAmounts_UsesNullThresholdAndZeroPackagingDefault()
    {
        var setting = ShippingOriginSetting.Create(
            shippingOriginId: ShippingOriginId.New(),
            costMode: ShippingCostMode.Postex,
            fixedAmountInNoor: null,
            packagingMode: ShippingPackagingMode.Postex,
            collectionType: ShippingCollectionType.PostexDropOff,
            courierCode: "POSTEX_EXPRESS",
            serviceType: "DGX_STANDARD");

        setting.CostMode.Should().Be(ShippingCostMode.Postex);
        setting.FixedAmountInNoor.Should().BeNull();
        setting.FreeShippingThresholdInNoor.Should().BeNull();
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
        setting.PackagingAmountInNoor.Should().Be(0m);
        setting.CollectionType.Should().Be(ShippingCollectionType.PostexDropOff);
        setting.CourierCode.Should().Be("POSTEX_EXPRESS");
        setting.ServiceType.Should().Be("DGX_STANDARD");
    }

    [Fact]
    public void Create_AllowsFixedCostModeWithPostexPackagingMode()
    {
        var setting = ShippingOriginSetting.Create(
            shippingOriginId: ShippingOriginId.New(),
            costMode: ShippingCostMode.Fixed,
            fixedAmountInNoor: 120_000m,
            packagingMode: ShippingPackagingMode.Postex,
            collectionType: ShippingCollectionType.PickUp,
            courierCode: "CHAPAR",
            serviceType: "CHAPAR",
            freeShippingThresholdInNoor: 500_000m,
            packagingAmountInNoor: 15_000m);

        setting.CostMode.Should().Be(ShippingCostMode.Fixed);
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
        setting.FixedAmountInNoor.Should().Be(120_000m);
        setting.PackagingAmountInNoor.Should().Be(15_000m);
    }

    [Fact]
    public void Create_RejectsEmptyOriginId()
    {
        var action = () => ShippingOriginSetting.Create(
            ShippingOriginId.Empty,
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");

        action.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOrigin_InvalidId);
    }

    [Fact]
    public void Create_RejectsNullFixedAmountWhenCostModeIsFixed()
    {
        var action = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Fixed,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");

        action.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_FixedAmountRequired);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(10.5)]
    [InlineData(0.0001)]
    public void Create_RejectsNegativeOrFractionalAmounts(double invalidValue)
    {
        var amount = (decimal)invalidValue;

        var fixedAction = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Fixed,
            amount,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");
        fixedAction.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidAmount);

        var thresholdAction = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            freeShippingThresholdInNoor: amount);
        thresholdAction.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidAmount);

        var packagingAction = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            packagingAmountInNoor: amount);
        packagingAction.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidAmount);
    }

    [Fact]
    public void Create_AcceptsMaxWholeNoorAmountAndRejectsOverflow()
    {
        var max = ShippingOriginSetting.MaxWholeNoorAmount;
        var valid = ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Fixed,
            max,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            freeShippingThresholdInNoor: max,
            packagingAmountInNoor: max);
        valid.FixedAmountInNoor.Should().Be(max);
        valid.FreeShippingThresholdInNoor.Should().Be(max);
        valid.PackagingAmountInNoor.Should().Be(max);

        var overflow = max + 1m;
        var action = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Fixed,
            overflow,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");
        action.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidAmount);

        var thresholdOverflow = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            freeShippingThresholdInNoor: overflow);
        thresholdOverflow.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidAmount);

        var packagingOverflow = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            packagingAmountInNoor: overflow);
        packagingOverflow.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidAmount);
    }

    [Fact]
    public void Create_RejectsUndefinedEnumsWithoutFallback()
    {
        var badCostMode = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            (ShippingCostMode)99,
            100m,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");
        badCostMode.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidCostMode);

        var badPackagingMode = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            (ShippingPackagingMode)99,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");
        badPackagingMode.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidPackagingMode);

        var badCollectionType = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            (ShippingCollectionType)99,
            "IR_POST",
            "EXPRESS");
        badCollectionType.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidCollectionType);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1POST")]
    [InlineData("_POST")]
    [InlineData("IR-POST")]
    [InlineData("IR POST")]
    [InlineData("پست")]
    [InlineData("A12345678901234567890123456789012")]
    public void Create_RejectsInvalidCourierAndServiceCodesWithoutFallback(string? invalidCode)
    {
        var badCourier = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            invalidCode!,
            "EXPRESS");
        badCourier.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidCourierCode);

        var badService = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            invalidCode!);
        badService.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidServiceType);
    }

    [Fact]
    public void Create_AcceptsCustomPatternValidServiceCodeNotInStrapiList()
    {
        var maxCode = "A" + new string('B', 30) + "9";
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "new_carrier_2027",
            maxCode.ToLowerInvariant());

        setting.CourierCode.Should().Be("NEW_CARRIER_2027");
        setting.ServiceType.Should().Be(maxCode);
    }

    [Theory]
    [InlineData("IR_POST", "EXPRESS")]
    [InlineData("IR_POST", "PRIORITY")]
    [InlineData("IR_POST", "POSTEXPRESS")]
    [InlineData("CHAPAR", "CHAPAR")]
    [InlineData("DEKAPOST", "DEKBETCITY")]
    [InlineData("DEKAPOST", "DEKINCITY")]
    [InlineData("DEKAPOST", "DEKBARBETCITY")]
    [InlineData("DEKAPOST", "DEKBARINCITY")]
    [InlineData("DEKAPOST", "DEKBACHBETCITY")]
    [InlineData("DEKAPOST", "DEKBACHINCITY")]
    [InlineData("POSTBAR", "POSTBAR_EXPRESS")]
    [InlineData("POSTEX_EXPRESS", "DGX_GOLD")]
    [InlineData("POSTEX_EXPRESS", "DGX_STANDARD")]
    [InlineData("POSTEX_EXPRESS", "DGX_BUSINESS")]
    [InlineData("COREPOSTING", "COREPOSTING_GOLD")]
    [InlineData("COREPOSTING", "COREPOSTING_CARD")]
    [InlineData("BAREXPRESS", "T2D")]
    [InlineData("BAREXPRESS", "T2T")]
    public void Create_AcceptsAllKnownCompatibleCourierServicePairs(string courierCode, string serviceType)
    {
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            courierCode,
            serviceType);

        setting.CourierCode.Should().Be(courierCode);
        setting.ServiceType.Should().Be(serviceType);
    }

    [Theory]
    [InlineData("IR_POST", "CHAPAR")]
    [InlineData("IR_POST", "T2T")]
    [InlineData("CHAPAR", "EXPRESS")]
    [InlineData("POSTEX_EXPRESS", "DEKBACHINCITY")]
    [InlineData("DEKAPOST", "PRIORITY")]
    [InlineData("COREPOSTING", "DGX_GOLD")]
    [InlineData("BAREXPRESS", "EXPRESS")]
    [InlineData("POSTBAR", "UNKNOWN_SERVICE")]
    public void Create_RejectsIncompatibleKnownCourierServicePairs(string courierCode, string serviceType)
    {
        var action = () => ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            courierCode,
            serviceType);

        action.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_IncompatibleCourierService);
    }

    [Fact]
    public void CollectionTypeCodes_RoundTripsAllApprovedValuesAndRejectsUnknown()
    {
        ShippingCollectionTypeCodes.ToCode(ShippingCollectionType.PickUp).Should().Be("pick_up");
        ShippingCollectionTypeCodes.ToCode(ShippingCollectionType.CourierDropOff).Should().Be("courier_drop_off");
        ShippingCollectionTypeCodes.ToCode(ShippingCollectionType.PostexDropOff).Should().Be("postex_drop_off");

        ShippingCollectionTypeCodes.FromCode("pick_up").Should().Be(ShippingCollectionType.PickUp);
        ShippingCollectionTypeCodes.FromCode("courier_drop_off").Should().Be(ShippingCollectionType.CourierDropOff);
        ShippingCollectionTypeCodes.FromCode("postex_drop_off").Should().Be(ShippingCollectionType.PostexDropOff);

        var badToCode = () => ShippingCollectionTypeCodes.ToCode((ShippingCollectionType)0);
        badToCode.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidCollectionType);

        var badFromCode = () => ShippingCollectionTypeCodes.FromCode("PICK_UP");
        badFromCode.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_InvalidCollectionType);
    }

    [Fact]
    public void ModeChanges_PreserveStoredManualAmountsAndValidateFixedRequirement()
    {
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Fixed,
            180_000m,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            freeShippingThresholdInNoor: 400_000m,
            packagingAmountInNoor: 25_000m);

        setting.ChangeCostMode(ShippingCostMode.Postex);
        setting.CostMode.Should().Be(ShippingCostMode.Postex);
        setting.FixedAmountInNoor.Should().Be(180_000m);
        setting.UpdatedAt.Should().NotBeNull();

        setting.ChangePackagingMode(ShippingPackagingMode.Postex);
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
        setting.PackagingAmountInNoor.Should().Be(25_000m);

        setting.ChangeCostMode(ShippingCostMode.Fixed);
        setting.CostMode.Should().Be(ShippingCostMode.Fixed);
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
        setting.FixedAmountInNoor.Should().Be(180_000m);
        setting.PackagingAmountInNoor.Should().Be(25_000m);

        var postexWithoutFixed = ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Postex,
            null,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS");

        var switchToFixed = () => postexWithoutFixed.ChangeCostMode(ShippingCostMode.Fixed);
        switchToFixed.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_FixedAmountRequired);
        postexWithoutFixed.CostMode.Should().Be(ShippingCostMode.Postex);
    }

    [Fact]
    public void Update_IsAtomicAndSkipsTimestampWhenUnchanged()
    {
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(),
            ShippingCostMode.Fixed,
            100_000m,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS",
            freeShippingThresholdInNoor: 500_000m,
            packagingAmountInNoor: 10_000m);

        setting.Update(
            ShippingCostMode.Fixed,
            100_000m,
            500_000m,
            ShippingPackagingMode.Manual,
            10_000m,
            ShippingCollectionType.CourierDropOff,
            "ir_post",
            "express");
        setting.UpdatedAt.Should().BeNull();

        var invalidUpdate = () => setting.Update(
            ShippingCostMode.Fixed,
            null,
            700_000m,
            ShippingPackagingMode.Postex,
            99_000m,
            ShippingCollectionType.PickUp,
            "CHAPAR",
            "CHAPAR");
        invalidUpdate.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ShippingOriginSetting_FixedAmountRequired);

        setting.CostMode.Should().Be(ShippingCostMode.Fixed);
        setting.FixedAmountInNoor.Should().Be(100_000m);
        setting.FreeShippingThresholdInNoor.Should().Be(500_000m);
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Manual);
        setting.PackagingAmountInNoor.Should().Be(10_000m);
        setting.CollectionType.Should().Be(ShippingCollectionType.CourierDropOff);
        setting.CourierCode.Should().Be("IR_POST");
        setting.ServiceType.Should().Be("EXPRESS");
        setting.UpdatedAt.Should().BeNull();

        setting.Update(
            ShippingCostMode.Postex,
            100_000m,
            null,
            ShippingPackagingMode.Postex,
            10_000m,
            ShippingCollectionType.PostexDropOff,
            "dekapost",
            "dekincity");

        setting.CostMode.Should().Be(ShippingCostMode.Postex);
        setting.FixedAmountInNoor.Should().Be(100_000m);
        setting.FreeShippingThresholdInNoor.Should().BeNull();
        setting.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
        setting.PackagingAmountInNoor.Should().Be(10_000m);
        setting.CollectionType.Should().Be(ShippingCollectionType.PostexDropOff);
        setting.CourierCode.Should().Be("DEKAPOST");
        setting.ServiceType.Should().Be("DEKINCITY");
        setting.UpdatedAt.Should().NotBeNull();
    }
}
