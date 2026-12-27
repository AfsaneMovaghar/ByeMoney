using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Settings;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class ShippingQuoteServiceTests
{
    [Theory]
    [InlineData(ShippingCostMode.Postex, ShippingPackagingMode.Manual, 11, 5, 16)]
    [InlineData(ShippingCostMode.Postex, ShippingPackagingMode.Postex, 8, 3, 11)]
    [InlineData(ShippingCostMode.Fixed, ShippingPackagingMode.Postex, 20, 3, 23)]
    public async Task CalculatesShippingAndPackagingOnce(ShippingCostMode mode, ShippingPackagingMode packaging,
        int expectedBase, int expectedPackaging, int expectedTotal)
    {
        var origin = Origin("west", 573);
        var setting = Setting(origin, mode, packaging);
        var (service, provider, _) = Service();
        PostexQuoteRequest? captured = null;
        provider.Setup(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Callback<PostexQuoteRequest, CancellationToken>((request, _) => captured = request)
            .ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(101, packaging == ShippingPackagingMode.Postex ? 21 : 0)));

        var result = await service.QuoteGroupAsync(Group(origin.OriginId), origin, setting, "259", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(expectedBase, result.Value.BaseShippingAmountInNoor);
        Assert.Equal(expectedPackaging, result.Value.PackagingAmountInNoor);
        Assert.Equal(expectedTotal, result.Value.ShippingAmountInNoor);
        Assert.Equal(140 + expectedTotal, result.Value.PayableTotalInNoor);
        Assert.Equal(101, result.Value.EstimatedCarrierCostIrr);
        Assert.NotNull(captured);
        Assert.Equal(573, captured.FromCityCode);
        Assert.Equal(259, captured.DestinationCityCode);
        Assert.Equal(700, captured.Parcel.WeightGrams);
        Assert.Equal(5, captured.Parcel.BoxTypeId);
        Assert.Equal(15, captured.Parcel.LengthCm);
        Assert.Equal(1400, captured.Parcel.DeclaredValueIrr);
        Assert.True(captured.Parcel.IsFragile);
        Assert.Equal(packaging == ShippingPackagingMode.Postex, captured.RequestPackaging);
        provider.Verify(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task TwoOriginsInSameCityUseTheirOwnSettingsAndFreeThreshold()
    {
        var first = Origin("west", 573);
        var second = Origin("east", 573);
        var (service, provider, _) = Service();
        var firstResult = await service.QuoteGroupAsync(Group(first.OriginId), first,
            Setting(first, threshold: 180m), "259", default);
        provider.Setup(x => x.QuoteAsync(It.Is<PostexQuoteRequest>(x => x.CourierCode == "CHAPAR" && x.ServiceType == "CHAPAR"),
            It.IsAny<CancellationToken>())).ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(250, 0)));
        var secondResult = await service.QuoteGroupAsync(Group(second.OriginId), second,
            Setting(second, courier: "CHAPAR", serviceType: "CHAPAR"), "259", default);

        Assert.True(firstResult.Value.IsFreeShipping);
        Assert.Equal(0m, firstResult.Value.ShippingAmountInNoor);
        Assert.Equal(30m, secondResult.Value.ShippingAmountInNoor);
        provider.Verify(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task FixedAndDigitalDoNotReadRateOrContactPostex()
    {
        var origin = Origin("west", 573);
        var (service, provider, settings) = Service();
        var fixedResult = await service.QuoteGroupAsync(Group(origin.OriginId), origin,
            Setting(origin, ShippingCostMode.Fixed), null, default);
        var course = new CartFactsLine(ProductItemType.Course, "course", null, "course", 1, 10, 0, 0, 10);
        var digital = new CartFactsGroup("digital", null, null, null, [course], new(10, 0, 0, 10, 10));
        var digitalResult = await service.QuoteGroupAsync(digital, null, null, null, default);
        Assert.Equal(25m, fixedResult.Value.ShippingAmountInNoor);
        Assert.Equal(0m, digitalResult.Value.ShippingAmountInNoor);
        provider.VerifyNoOtherCalls();
        settings.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("0.5")]
    public async Task InvalidRateIsConfigurationFailureWithoutHttp(string? rate)
    {
        var origin = Origin("west", 573);
        var (service, provider, _) = Service(rate);
        var result = await service.QuoteGroupAsync(Group(origin.OriginId), origin, Setting(origin), "259", default);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidOriginSetting, result.ErrorCode);
        provider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RejectsMismatchedSettingAndMissingDestination()
    {
        var origin = Origin("west", 573);
        var other = Origin("east", 259);
        var (service, provider, _) = Service();
        var mismatch = await service.QuoteGroupAsync(Group(origin.OriginId), origin, Setting(other), "259", default);
        var missingCity = await service.QuoteGroupAsync(Group(origin.OriginId), origin, Setting(origin), null, default);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidOriginSetting, mismatch.ErrorCode);
        Assert.Equal(ShippingQuoteErrorCodes.DestinationRequired, missingCity.ErrorCode);
        Assert.Equal(ResultStatus.Failure, missingCity.Status);
        provider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task RejectsMalformedParcelWithoutCallingPostex()
    {
        var origin = Origin("west", 573);
        var (service, provider, _) = Service();
        var group = Group(origin.OriginId);
        var malformed = group with { Items = [group.Items[0] with { Parcel = null }] };
        var invalid = await service.QuoteGroupAsync(malformed, origin, Setting(origin), "259", default);
        Assert.Equal(PostexQuoteErrorCodes.InvalidInput, invalid.ErrorCode);
        provider.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(PostexQuoteErrorCodes.Authentication)]
    [InlineData(PostexQuoteErrorCodes.RateLimited)]
    [InlineData(PostexQuoteErrorCodes.ServiceUnavailable)]
    [InlineData(PostexQuoteErrorCodes.Timeout)]
    [InlineData(PostexQuoteErrorCodes.Network)]
    [InlineData(PostexQuoteErrorCodes.InvalidResponse)]
    public async Task PostexOutageFallsBackToPositiveFixedRateAndManualPackaging(string outageCode)
    {
        var origin = Origin("west", 573);
        var setting = Setting(origin, ShippingCostMode.Postex, ShippingPackagingMode.Postex, fixedAmount: 20m, packagingAmount: 5m);
        var (service, provider, _) = Service();
        provider.Setup(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("outage", outageCode));

        var result = await service.QuoteGroupAsync(Group(origin.OriginId), origin, setting, "259", default);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.UsedFallback);
        Assert.Equal(outageCode, result.Value.FallbackReason);
        Assert.Equal(ShippingCostMode.Fixed, result.Value.AppliedCostMode);
        Assert.Equal(ShippingPackagingMode.Manual, result.Value.AppliedPackagingMode);
        Assert.Equal(20m, result.Value.BaseShippingAmountInNoor);
        Assert.Equal(5m, result.Value.PackagingAmountInNoor);
        Assert.Equal(25m, result.Value.ShippingAmountInNoor);
        Assert.Equal(165m, result.Value.PayableTotalInNoor);
        Assert.Null(result.Value.EstimatedCarrierCostIrr);
        Assert.Equal(ShippingQuoteLabels.FallbackShipping, result.Value.RuleLabel);
        Assert.Equal(ShippingCostMode.Postex, setting.CostMode);
        Assert.Equal(ShippingPackagingMode.Postex, setting.PackagingMode);
    }

    [Theory]
    [InlineData(PostexQuoteErrorCodes.InvalidInput)]
    [InlineData(PostexQuoteErrorCodes.BusinessRejected)]
    [InlineData(PostexQuoteErrorCodes.NotConfigured)]
    public async Task NonOutageErrorsDoNotFallBack(string errorCode)
    {
        var origin = Origin("west", 573);
        var setting = Setting(origin, ShippingCostMode.Postex, ShippingPackagingMode.Manual, fixedAmount: 20m, packagingAmount: 5m);
        var (service, provider, _) = Service();
        provider.Setup(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("rejected", errorCode));

        var result = await service.QuoteGroupAsync(Group(origin.OriginId), origin, setting, "259", default);

        Assert.False(result.IsSuccess);
        Assert.Equal(errorCode, result.ErrorCode);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    public async Task PostexOutageWithoutPositiveFallbackReturnsControlledError(int? fixedAmount)
    {
        var origin = Origin("west", 573);
        var setting = Setting(origin, ShippingCostMode.Postex, ShippingPackagingMode.Manual,
            fixedAmount: fixedAmount.HasValue ? fixedAmount.Value : null, packagingAmount: 5m);
        var (service, provider, _) = Service();
        provider.Setup(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("outage", PostexQuoteErrorCodes.ServiceUnavailable));

        var result = await service.QuoteGroupAsync(Group(origin.OriginId), origin, setting, "259", default);

        Assert.False(result.IsSuccess);
        Assert.Equal(ShippingQuoteErrorCodes.FallbackUnavailable, result.ErrorCode);
        Assert.Equal(ResultStatus.Conflict, result.Status);
    }

    [Fact]
    public async Task FixedWithPostexPackagingReplacesOnlyPackagingOnOutage()
    {
        var origin = Origin("west", 573);
        var setting = Setting(origin, ShippingCostMode.Fixed, ShippingPackagingMode.Postex, fixedAmount: 18m, packagingAmount: 7m);
        var (service, provider, _) = Service();
        provider.Setup(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("timeout", PostexQuoteErrorCodes.Timeout));

        var result = await service.QuoteGroupAsync(Group(origin.OriginId), origin, setting, "259", default);

        Assert.True(result.IsSuccess);
        Assert.True(result.Value.UsedFallback);
        Assert.Equal(PostexQuoteErrorCodes.Timeout, result.Value.FallbackReason);
        Assert.Equal(18m, result.Value.BaseShippingAmountInNoor);
        Assert.Equal(7m, result.Value.PackagingAmountInNoor);
        Assert.Equal(25m, result.Value.ShippingAmountInNoor);
        Assert.Equal(ShippingPackagingMode.Postex, setting.PackagingMode);
    }

    [Fact]
    public async Task OneOriginFallbackAlongsideOnlineOriginAndAutomaticRecovery()
    {
        var first = Origin("west", 573);
        var second = Origin("east", 259);
        var firstSetting = Setting(first, fixedAmount: 20m, packagingAmount: 5m);
        var secondSetting = Setting(second, fixedAmount: 30m, packagingAmount: 4m, courier: "CHAPAR", serviceType: "CHAPAR");
        var (service, provider, _) = Service();
        provider.SetupSequence(x => x.QuoteAsync(It.Is<PostexQuoteRequest>(r => r.FromCityCode == 573), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("down", PostexQuoteErrorCodes.ServiceUnavailable))
            .ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(120, 0)));
        provider.Setup(x => x.QuoteAsync(It.Is<PostexQuoteRequest>(r => r.FromCityCode == 259), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(200, 0)));

        var firstFallback = await service.QuoteGroupAsync(Group(first.OriginId), first, firstSetting, "259", default);
        var secondOnline = await service.QuoteGroupAsync(Group(second.OriginId), second, secondSetting, "259", default);
        var firstRecovered = await service.QuoteGroupAsync(Group(first.OriginId), first, firstSetting, "259", default);

        Assert.True(firstFallback.Value.UsedFallback);
        Assert.Equal(25m, firstFallback.Value.ShippingAmountInNoor);
        Assert.False(secondOnline.Value.UsedFallback);
        Assert.Equal(24m, secondOnline.Value.ShippingAmountInNoor);
        Assert.False(firstRecovered.Value.UsedFallback);
        Assert.Null(firstRecovered.Value.FallbackReason);
        Assert.Equal(17m, firstRecovered.Value.ShippingAmountInNoor);
        Assert.Equal(120, firstRecovered.Value.EstimatedCarrierCostIrr);
    }

    [Fact]
    public async Task OverLimitDeclaredValueIsNotAServiceFailure()
    {
        const int net = 500000001;
        var origin = Origin("west", 573);
        var (service, provider, _) = Service();
        var line = Group(origin.OriginId).Items[0] with
        {
            Quantity = 1, BasePriceInNoor = net, ItemDiscountInNoor = 0,
            CouponDiscountInNoor = 0, NetAmountInNoor = net
        };
        var group = Group(origin.OriginId) with { Items = [line], Totals = new(net, 0, 0, net, net) };
        var result = await service.QuoteGroupAsync(group, origin, Setting(origin), "259", default);
        Assert.Equal(PostexQuoteErrorCodes.InvalidInput, result.ErrorCode);
        provider.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task FullyDiscountedGoodsUseTenThousandTomanDeclaredValue()
    {
        var origin = Origin("west", 573);
        var (service, provider, _) = Service();
        var line = Group(origin.OriginId).Items[0] with { CouponDiscountInNoor = 180, NetAmountInNoor = 0 };
        var group = Group(origin.OriginId) with { Items = [line], Totals = new(200, 20, 180, 180, 0) };
        provider.Setup(x => x.QuoteAsync(It.Is<PostexQuoteRequest>(r => r.Parcel.DeclaredValueIrr == 100_000),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(100, 0)));

        var result = await service.QuoteGroupAsync(group, origin, Setting(origin), "259", default);

        Assert.True(result.IsSuccess);
        Assert.Equal(15m, result.Value.PayableTotalInNoor);
        provider.Verify(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task SinglePrepareMixedBasketUsesOnlyPhysicalValueAndWeight()
    {
        var origin = Origin("west", 573);
        var physical = Group(origin.OriginId).Items[0];
        var digital = new CartFactsLine(ProductItemType.Course, "course", null, "course", 1, 1000, 0, 0, 1000);
        var response = new CartFactsPrepareResponse("facts-v1", Guid.NewGuid(), Guid.NewGuid(), "buyer", "reserved",
            DateTime.UtcNow.AddMinutes(5), null, null, null, "259", origin.OriginId, origin.DisplayName,
            [physical, digital], new(1200, 20, 40, 1180, 1140));
        var (service, provider, _) = Service();
        provider.Setup(x => x.QuoteAsync(It.Is<PostexQuoteRequest>(r => r.Parcel.DeclaredValueIrr == 1400 && r.Parcel.WeightGrams == 700),
            It.IsAny<CancellationToken>())).ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(100, 0)));
        var result = await service.QuoteSinglePrepareAsync(response, origin, Setting(origin), default);
        Assert.Equal(1155m, result.Value.PayableTotalInNoor);
    }

    private static ShippingOrigin Origin(string slug, int city) => ShippingOrigin.Create(
        ShippingOriginId.New(), slug, FinancialScope.TarheElahi, slug,
        ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "north"),
        ShippingSenderProfile.Create("first", "last", "09121111111", "02111111111", "street 1", city, "city"), true);

    private static ShippingOriginSetting Setting(ShippingOrigin origin, ShippingCostMode mode = ShippingCostMode.Postex,
        ShippingPackagingMode packaging = ShippingPackagingMode.Manual, decimal? threshold = null,
        string courier = "IR_POST", string serviceType = "EXPRESS",
        decimal? fixedAmount = 20m, decimal packagingAmount = 5m) => ShippingOriginSetting.Create(origin.Id, mode,
            fixedAmount, packaging, ShippingCollectionType.CourierDropOff, courier, serviceType, threshold, packagingAmount);

    private static CartFactsGroup Group(string originId) => new($"origin:{originId}", null, originId, originId,
        [new CartFactsLine(ProductItemType.Product, "product", null, "product", 2, 100, 20, 40, 140,
            Parcel: new CartFactsParcel(700, 10, 10, 15, true, 4))], new(200, 20, 40, 180, 140));

    private static (ShippingQuoteService Service, Mock<IPostexQuoteClient> Provider, Mock<ISystemSettingRepository> Settings) Service(string? rate = "10")
    {
        var provider = new Mock<IPostexQuoteClient>(MockBehavior.Strict);
        var settings = new Mock<ISystemSettingRepository>(MockBehavior.Strict);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>())).ReturnsAsync(rate);
        return (new ShippingQuoteService(provider.Object, settings.Object), provider, settings);
    }
}
