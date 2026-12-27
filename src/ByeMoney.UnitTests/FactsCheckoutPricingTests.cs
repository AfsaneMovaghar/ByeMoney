using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Settings;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class FactsCheckoutPricingTests
{
    private readonly Mock<ICartFactsClient> facts = new(MockBehavior.Strict);
    private readonly Mock<IPostexQuoteClient> postex = new(MockBehavior.Strict);
    private readonly Mock<ISystemSettingRepository> settings = new(MockBehavior.Strict);
    private readonly Mock<IShippingOriginStore> origins = new(MockBehavior.Strict);
    private readonly ShippingAddress address = new("address-v1", "province", "city", "1234567890",
        "street", "receiver", "09121111111", "city-id");

    [Fact]
    public async Task MixedSingleCartFreeGoodsStillChargesShippingAndPreservesZeroValue()
    {
        var origin = AddOrigin("west", 20);
        var physical = Product("p1", 100, 100);
        var course = new CartFactsLine(ProductItemType.Course, "course", null, "course", 1, 50, 0, 0, 50);
        CartItemInput[] selected = [new("p1", ProductItemType.Product), new("course")];
        var cart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", selected, "FREE",
            FinancialScope.TarheElahi, true);
        ReadRate();
        facts.Setup(x => x.PrepareSingleAsync(It.Is<CartFactsPrepareRequest>(r =>
                r.CartId == cart.ReservationId && r.CouponCode == "FREE" && r.Items.SequenceEqual(selected)),
            It.IsAny<CancellationToken>())).ReturnsAsync(Result<CartFactsPrepareResponse>.Success(
            new("facts-v1", cart.ReservationId, cart.ReservationId, "buyer", "reserved", cart.ExpiresAtUtc,
                "FREE", address.Version, address, "259", origin.OriginId, origin.DisplayName,
                [physical, course], new(150, 0, 100, 150, 50))));

        var result = await Service().PrepareSingleAsync(cart, cart.FactsSelection!, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(25m, result.Value.ShippingAmountInNoor);
        Assert.Equal(75m, result.Value.PriceInNoor);
        Assert.Null(result.Value.ShippingOriginCityId);
        Assert.NotNull(result.Value.ShippingSnapshot);
        Assert.Equal("north", result.Value.ShippingSnapshot!.RegionCode);
        Assert.Equal(259, result.Value.ShippingSnapshot.DestinationCityCode);
        Assert.Equal(573, result.Value.ShippingSnapshot.Sender.CityId);
        Assert.Equal(20m, result.Value.ShippingSnapshot.BaseShippingAmountInNoor);
        Assert.False(result.Value.ShippingSnapshot.UsedFallback);
        Assert.Equal(0, result.Value.Items[0].Parcel!.DeclaredValueIrr);
        Assert.True(result.Value.Items[0].Parcel!.IsComplete);
        Assert.Null(result.Value.Items[1].Parcel);
        postex.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task BatchPreviewAndPrepareUseIndependentOriginsAndOneCoupon()
    {
        var first = AddOrigin("west", 20);
        var second = AddOrigin("east", 40);
        var group1 = Group(first, Product("p1", 100, 100));
        var group2 = Group(second, Product("p2", 200, 0));
        var totals = new CartFactsGoodsTotals(300, 0, 100, 300, 200);
        CartItemInput[] selected = [new("p1", ProductItemType.Product), new("p2", ProductItemType.Product)];
        var batch = CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi,
            selected, "FREE", true);
        var version = Guid.NewGuid();
        ReadRate();
        facts.Setup(x => x.PreviewAsync(It.IsAny<CartFactsPreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPreviewResponse>.Success(new("facts-v1", "Batch", "FREE",
                address.Version, address, "259", [group1, group2], totals)));
        facts.Setup(x => x.PrepareBatchAsync(It.Is<BatchCartFactsPrepareRequest>(r =>
                r.ReservationSetId == batch.Id && r.CouponCode == "FREE"), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BatchCartFactsPrepareResponse>.Success(new("batch-facts-v1", batch.Id, "buyer",
                "reserved", version, batch.ExpiresAtUtc, "FREE", address.Version, address, "259",
                [group1 with { ReservationId = Guid.NewGuid() }, group2 with { ReservationId = Guid.NewGuid() }], totals)));

        var preview = await Service().PreviewAsync(batch, default);
        var reserved = await Service().PrepareBatchAsync(batch, default);
        reserved.Freeze(batch);

        Assert.Equal(270m, preview.Quote.Totals.PriceInNoor);
        Assert.Equal(preview.Quote.Totals, batch.Totals);
        Assert.Equal(100m, batch.Totals!.CouponDiscountInNoor);
        Assert.Equal(version, batch.QuoteVersion);
        Assert.Equal(CheckoutBatchStatus.Ready, batch.Status);
        Assert.Equal(2, batch.Groups.Count);
        postex.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewDoesNotReserveAndPrepareRecalculatesChangedOriginTariff()
    {
        var origin = AddOrigin("west", 20);
        var product = Product("p1", 100, 0);
        var group = Group(origin, product);
        var selection = new[] { new CartItemInput("p1", ProductItemType.Product) };
        var batch = CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi,
            selection, null, true);
        facts.Setup(x => x.PreviewAsync(It.IsAny<CartFactsPreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPreviewResponse>.Success(new("facts-v1", "Cart", null,
                address.Version, address, "259", [group], group.Totals)));

        var preview = await Service().PreviewAsync(batch, default);
        Assert.Equal(125m, preview.Quote.Totals.PriceInNoor);
        facts.Verify(x => x.PrepareSingleAsync(It.IsAny<CartFactsPrepareRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        var updated = ShippingOriginSetting.Create(origin.Id, ShippingCostMode.Fixed, 50,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS",
            packagingAmountInNoor: 5);
        origins.Setup(x => x.GetOriginSettingAsync(origin.Id, It.IsAny<CancellationToken>())).ReturnsAsync(updated);
        ReadRate();
        var cart = Cart.Create(Guid.NewGuid(), batch.BuyerId.Value, "buyer", selection, null,
            FinancialScope.TarheElahi, true);
        facts.Setup(x => x.PrepareSingleAsync(It.IsAny<CartFactsPrepareRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPrepareResponse>.Success(new("facts-v1", cart.ReservationId,
                cart.ReservationId, "buyer", "reserved", cart.ExpiresAtUtc, null, address.Version, address, "259",
                origin.OriginId, origin.DisplayName, [product], group.Totals)));

        var result = await Service().PrepareSingleAsync(cart, selection, default);
        Assert.True(result.IsSuccess);
        Assert.Equal(155m, result.Value.PriceInNoor);
    }

    [Fact]
    public async Task PreviewRejectsInactiveRegionWithoutCallingPostex()
    {
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "north", isActive: false);
        var origin = ShippingOrigin.Create(ShippingOriginId.New(), "west", FinancialScope.TarheElahi, "west",
            region, ShippingSenderProfile.Create("first", "last", "09121111111", "02111111111", "street", 573, "city"), false);
        var setting = ShippingOriginSetting.Create(origin.Id, ShippingCostMode.Postex, 20,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS", packagingAmountInNoor: 5);
        origins.Setup(x => x.GetOriginBySlugForSellerAsync("west", FinancialScope.TarheElahi, It.IsAny<CancellationToken>())).ReturnsAsync(origin);
        origins.Setup(x => x.GetOriginSettingAsync(origin.Id, It.IsAny<CancellationToken>())).ReturnsAsync(setting);
        origins.Setup(x => x.GetRegionByIdAsync(region.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>())).ReturnsAsync(region);
        var product = Product("p1", 100, 0);
        var group = Group(origin, product);
        var selection = new[] { new CartItemInput("p1", ProductItemType.Product) };
        var batch = CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi, selection, null, true);
        facts.Setup(x => x.PreviewAsync(It.IsAny<CartFactsPreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPreviewResponse>.Success(new("facts-v1", "Cart", null,
                address.Version, address, "259", [group], group.Totals)));

        var ex = await Assert.ThrowsAsync<ReservationException>(() => Service().PreviewAsync(batch, default));

        Assert.Equal(ShippingQuoteErrorCodes.InvalidOriginSetting, ex.Error.Code);
        Assert.Equal(409, ex.HttpStatus);
        postex.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewPostexWithoutDestinationCityReturnsDistinct400Code()
    {
        var origin = AddOrigin("west", 20, ShippingCostMode.Postex);
        var product = Product("p1", 100, 0);
        var group = Group(origin, product);
        var selection = new[] { new CartItemInput("p1", ProductItemType.Product) };
        var batch = CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi, selection, null, true);
        ReadRate();
        facts.Setup(x => x.PreviewAsync(It.IsAny<CartFactsPreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPreviewResponse>.Success(new("facts-v1", "Cart", null,
                null, null, null, [group], group.Totals)));

        var ex = await Assert.ThrowsAsync<ReservationException>(() => Service().PreviewAsync(batch, default));

        Assert.Equal(ShippingQuoteErrorCodes.DestinationRequired, ex.Error.Code);
        Assert.Equal(400, ex.HttpStatus);
        postex.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PreviewReadsRateOnceForMultiplePostexOriginsAndSupportsFallbackBesideOnline()
    {
        var first = AddOrigin("west", 20, ShippingCostMode.Postex);
        var second = AddOrigin("east", 30, ShippingCostMode.Postex);
        var g1 = Group(first, Product("p1", 100, 0));
        var g2 = Group(second, Product("p2", 100, 0));
        var selection = new[] { new CartItemInput("p1", ProductItemType.Product), new CartItemInput("p2", ProductItemType.Product) };
        var batch = CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi, selection, null, true);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>()))
            .ReturnsAsync("10");
        facts.Setup(x => x.PreviewAsync(It.IsAny<CartFactsPreviewRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPreviewResponse>.Success(new("facts-v1", "Batch", null,
                address.Version, address, "259", [g1, g2], new(200, 0, 0, 200, 200))));
        postex.SetupSequence(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("down", PostexQuoteErrorCodes.ServiceUnavailable))
            .ReturnsAsync(Result<PostexQuotePrice>.Success(new PostexQuotePrice(110, 0)));

        var preview = await Service().PreviewAsync(batch, default);

        Assert.Equal(25m, preview.Quote.Groups[0].Totals.ShippingAmountInNoor);
        Assert.Equal(ShippingQuoteLabels.FallbackShipping, preview.Quote.Groups[0].ShippingRuleLabel);
        Assert.Equal(16m, preview.Quote.Groups[1].Totals.ShippingAmountInNoor);
        Assert.Equal(241m, preview.Quote.Totals.PriceInNoor);
        settings.Verify(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task PrepareBatchOutageWithoutPositiveFallbackReturnsControlledConflict()
    {
        var origin = AddOrigin("west", 0, ShippingCostMode.Postex);
        var group = Group(origin, Product("p1", 100, 0));
        var selection = new[] { new CartItemInput("p1", ProductItemType.Product) };
        var batch = CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi, selection, null, true);
        ReadRate();
        facts.Setup(x => x.PrepareBatchAsync(It.IsAny<BatchCartFactsPrepareRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BatchCartFactsPrepareResponse>.Success(new("batch-facts-v1", batch.Id, "buyer",
                "reserved", Guid.NewGuid(), batch.ExpiresAtUtc, null, address.Version, address, "259",
                [group with { ReservationId = Guid.NewGuid() }], group.Totals)));
        postex.Setup(x => x.QuoteAsync(It.IsAny<PostexQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("timeout", PostexQuoteErrorCodes.Timeout));

        var ex = await Assert.ThrowsAsync<ReservationException>(() => Service().PrepareBatchAsync(batch, default));

        Assert.Equal(ShippingQuoteErrorCodes.FallbackUnavailable, ex.Error.Code);
        Assert.Equal(409, ex.HttpStatus);
    }

    private FactsCheckoutPricing Service() => new(facts.Object, new(postex.Object, settings.Object),
        origins.Object, settings.Object, NullLogger<FactsCheckoutPricing>.Instance);

    private void ReadRate() => settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor,
        It.IsAny<CancellationToken>())).ReturnsAsync("10");

    private ShippingOrigin AddOrigin(string slug, decimal amount, ShippingCostMode costMode = ShippingCostMode.Fixed)
    {
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "north");
        var origin = ShippingOrigin.Create(ShippingOriginId.New(), slug, FinancialScope.TarheElahi, slug,
            region,
            ShippingSenderProfile.Create("first", "last", "09121111111", "02111111111", "street", 573, "city"), true);
        var setting = ShippingOriginSetting.Create(origin.Id, costMode, amount,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS",
            packagingAmountInNoor: 5);
        origins.Setup(x => x.GetOriginBySlugForSellerAsync(slug, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(origin);
        origins.Setup(x => x.GetOriginSettingAsync(origin.Id, It.IsAny<CancellationToken>())).ReturnsAsync(setting);
        origins.Setup(x => x.GetRegionByIdAsync(region.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(region);
        return origin;
    }

    private static CartFactsLine Product(string id, decimal price, decimal coupon) =>
        new(ProductItemType.Product, id, null, id, 1, price, 0, coupon, price - coupon,
            Parcel: new(350, 10, 10, 15, false, 4));

    private static CartFactsGroup Group(ShippingOrigin origin, CartFactsLine item) =>
        new($"origin:{origin.OriginId}", null, origin.OriginId, origin.DisplayName, [item],
            new(item.BasePriceInNoor, 0, item.CouponDiscountInNoor, item.BasePriceInNoor, item.NetAmountInNoor));
}
