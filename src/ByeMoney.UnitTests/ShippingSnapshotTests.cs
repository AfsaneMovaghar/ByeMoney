using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Commands.CreatePhysicalShipment;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Settings;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using ByeMoney.Infrastructure.Modules.PostexIntegration;
using ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class ShippingSnapshotTests
{
    private static readonly ShippingAddress BuyerAddress = new(
        "addr-v1", "خراسان رضوی", "مشهد", "9187654321", "خیابان احمدآباد پلاک ۱۰", "علی رضایی", "09123334455", "city-doc-1");

    [Fact]
    public void CartSetQuoteFreezesSnapshotClearsLegacyCityIdAndReopenClearsSnapshot()
    {
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var sender = CreateSender(573, "رامسر", "خیابان مطهری ۱۲", lat: 36.92, lon: 50.65);
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(), ShippingCostMode.Postex, 120m,
            ShippingPackagingMode.Postex, ShippingCollectionType.PickUp, "IR_POST", "EXPRESS",
            packagingAmountInNoor: 15m);
        var snapshot = CartShippingSnapshot.Create(
            region, 259, sender, setting,
            ShippingCostMode.Fixed, ShippingPackagingMode.Manual,
            isFreeShipping: false, baseShippingAmountInNoor: 120m,
            usedFallback: true, fallbackReason: PostexQuoteErrorCodes.Timeout);

        var cart = Cart.Create(
            Guid.NewGuid(), Guid.NewGuid(), "buyer-1",
            [new CartItemInput("prod-1", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi, true);
        cart.SetQuote(
            [new CartQuoteItem("prod-1", "روغن زرد", 500m, 0m, 0m, 500m, ProductItemType.Product,
                Parcel: new ParcelFacts(500, 10, 10, 15, 5000m > 0 ? 5000L : 0L, false, 4))],
            shippingAmountInNoor: 135m,
            shippingRuleLabel: "نرخ جایگزین",
            shippingAddress: BuyerAddress,
            shippingOriginId: "ramsar",
            shippingOriginLabel: "انبار رامسر",
            shippingOriginCityId: 999,
            packagingAmountInNoor: 15m,
            estimatedCarrierCostIrr: null,
            requestPostexPackaging: true,
            shippingSnapshot: snapshot);

        Assert.Null(cart.ShippingOriginCityId);
        Assert.NotNull(cart.ShippingSnapshot);
        Assert.Equal("north", cart.ShippingSnapshot!.RegionCode);
        Assert.Equal(259, cart.ShippingSnapshot.DestinationCityCode);
        Assert.True(cart.ShippingSnapshot.UsedFallback);
        Assert.Equal(PostexQuoteErrorCodes.Timeout, cart.ShippingSnapshot.FallbackReason);
        Assert.Equal(ShippingCostMode.Postex, cart.ShippingSnapshot.ConfiguredCostMode);
        Assert.Equal(ShippingCostMode.Fixed, cart.ShippingSnapshot.AppliedCostMode);
        Assert.Equal(ShippingPackagingMode.Postex, cart.ShippingSnapshot.ConfiguredPackagingMode);
        Assert.Equal(ShippingPackagingMode.Manual, cart.ShippingSnapshot.AppliedPackagingMode);
        Assert.True(cart.RequestPostexPackaging);

        cart.Fail();
        cart.RecordSynchronization(true, null);
        cart.Reopen();

        Assert.Null(cart.ShippingSnapshot);
    }

    [Fact]
    public void CartSetQuoteRejectsMismatchedShippingBreakdown()
    {
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var sender = CreateSender(573, "رامسر", "خیابان مطهری ۱۲", lat: 36.92, lon: 50.65);
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(), ShippingCostMode.Fixed, 100m,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS",
            packagingAmountInNoor: 20m);
        var snapshot = CartShippingSnapshot.Create(
            region, 259, sender, setting,
            ShippingCostMode.Fixed, ShippingPackagingMode.Manual,
            isFreeShipping: false, baseShippingAmountInNoor: 100m,
            usedFallback: false, fallbackReason: null);
        var cart = Cart.Create(
            Guid.NewGuid(), Guid.NewGuid(), "buyer-1",
            [new CartItemInput("prod-1", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi, true);

        Assert.Throws<ArgumentException>(() => cart.SetQuote(
            [new CartQuoteItem("prod-1", "روغن", 500m, 0m, 0m, 500m, ProductItemType.Product,
                Parcel: new ParcelFacts(500, 10, 10, 15, 5000L, false, 4))],
            shippingAmountInNoor: 119m,
            shippingAddress: BuyerAddress,
            shippingOriginId: "ramsar",
            shippingOriginLabel: "انبار رامسر",
            packagingAmountInNoor: 20m,
            shippingSnapshot: snapshot));
    }

    [Fact]
    public void SnapshotRejectsMissingCoordinatesForPickUpAndInconsistentFallback()
    {
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "east", "شرق");
        var noCoordsSender = CreateSender(1, "تهران", "خیابان ولیعصر ۱", lat: null, lon: null);
        var pickupSetting = ShippingOriginSetting.Create(
            ShippingOriginId.New(), ShippingCostMode.Fixed, 100m,
            ShippingPackagingMode.Manual, ShippingCollectionType.PickUp, "IR_POST", "EXPRESS");

        Assert.Throws<DomainException>(() => CartShippingSnapshot.Create(
            region, 259, noCoordsSender, pickupSetting,
            ShippingCostMode.Fixed, ShippingPackagingMode.Manual,
            isFreeShipping: false, baseShippingAmountInNoor: 100m,
            usedFallback: false, fallbackReason: null));

        var dropOffSetting = ShippingOriginSetting.Create(
            ShippingOriginId.New(), ShippingCostMode.Fixed, 100m,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS");

        Assert.Throws<DomainException>(() => CartShippingSnapshot.Create(
            region, 259, noCoordsSender, dropOffSetting,
            ShippingCostMode.Fixed, ShippingPackagingMode.Manual,
            isFreeShipping: false, baseShippingAmountInNoor: 100m,
            usedFallback: true, fallbackReason: null));

        Assert.Throws<DomainException>(() => CartShippingSnapshot.Create(
            region, 259, noCoordsSender, dropOffSetting,
            ShippingCostMode.Fixed, ShippingPackagingMode.Manual,
            isFreeShipping: true, baseShippingAmountInNoor: 10m,
            usedFallback: false, fallbackReason: null));
    }

    [Fact]
    public async Task SameCityOriginsFreezeIndependentSnapshotsAndFallbackKeepsRequestPackaging()
    {
        var facts = new Mock<ICartFactsClient>(MockBehavior.Strict);
        var postex = new Mock<IPostexQuoteClient>(MockBehavior.Strict);
        var settings = new Mock<ISystemSettingRepository>(MockBehavior.Strict);
        var origins = new Mock<IShippingOriginStore>(MockBehavior.Strict);

        var eastRegion = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "east", "شرق");
        var westRegion = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "west", "غرب");
        var eastOrigin = ShippingOrigin.Create(
            ShippingOriginId.New(), "tehran-east", FinancialScope.TarheElahi, "انبار شرق تهران",
            eastRegion, CreateSender(1, "تهران", "خیابان پیروزی ۱۰", "09121110001", "02177000001", 35.69, 51.48), true);
        var westOrigin = ShippingOrigin.Create(
            ShippingOriginId.New(), "tehran-west", FinancialScope.TarheElahi, "انبار غرب تهران",
            westRegion, CreateSender(1, "تهران", "خیابان آزادی ۲۰", "09121110002", "02166000002"), true);
        var eastSetting = ShippingOriginSetting.Create(
            eastOrigin.Id, ShippingCostMode.Postex, 150m,
            ShippingPackagingMode.Postex, ShippingCollectionType.PickUp, "IR_POST", "EXPRESS",
            packagingAmountInNoor: 25m);
        var westSetting = ShippingOriginSetting.Create(
            westOrigin.Id, ShippingCostMode.Fixed, 90m,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "PRIORITY",
            packagingAmountInNoor: 10m);

        origins.Setup(x => x.GetOriginBySlugForSellerAsync("tehran-east", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(eastOrigin);
        origins.Setup(x => x.GetOriginBySlugForSellerAsync("tehran-west", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(westOrigin);
        origins.Setup(x => x.GetOriginSettingAsync(eastOrigin.Id, It.IsAny<CancellationToken>())).ReturnsAsync(eastSetting);
        origins.Setup(x => x.GetOriginSettingAsync(westOrigin.Id, It.IsAny<CancellationToken>())).ReturnsAsync(westSetting);
        origins.Setup(x => x.GetRegionByIdAsync(eastRegion.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(eastRegion);
        origins.Setup(x => x.GetRegionByIdAsync(westRegion.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(westRegion);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>()))
            .ReturnsAsync("10");

        postex.Setup(x => x.QuoteAsync(It.Is<PostexQuoteRequest>(r => r.FromCityCode == 1 && r.RequestPackaging),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<PostexQuotePrice>.Conflict("timeout", PostexQuoteErrorCodes.Timeout));

        var p1 = new CartFactsLine(ProductItemType.Product, "p1", null, "روغن زرد شرق", 1, 500, 0, 0, 500,
            Parcel: new(400, 10, 10, 15, false, 4));
        var p2 = new CartFactsLine(ProductItemType.Product, "p2", null, "روغن زرد غرب", 1, 400, 0, 0, 400,
            Parcel: new(300, 10, 10, 15, false, 4));
        var g1 = new CartFactsGroup("origin:tehran-east", Guid.NewGuid(), "tehran-east", "نام قدیمی شرق", [p1], new(500, 0, 0, 500, 500));
        var g2 = new CartFactsGroup("origin:tehran-west", Guid.NewGuid(), "tehran-west", "نام قدیمی غرب", [p2], new(400, 0, 0, 400, 400));

        var batch = CheckoutBatch.Create(
            Guid.NewGuid(), Guid.NewGuid(), "buyer-1", FinancialScope.TarheElahi,
            [new("p1", ProductItemType.Product), new("p2", ProductItemType.Product)], null, true);
        var quoteVersion = Guid.NewGuid();
        facts.Setup(x => x.PrepareBatchAsync(It.IsAny<BatchCartFactsPrepareRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<BatchCartFactsPrepareResponse>.Success(new(
                "batch-facts-v1", batch.Id, "buyer-1", "reserved", quoteVersion, batch.ExpiresAtUtc,
                null, BuyerAddress.Version, BuyerAddress, "259", [g1, g2], new(900, 0, 0, 900, 900))));

        var pricing = new FactsCheckoutPricing(
            facts.Object, new ShippingQuoteService(postex.Object, settings.Object),
            origins.Object, settings.Object, NullLogger<FactsCheckoutPricing>.Instance);

        var reserved = await pricing.PrepareBatchAsync(batch, default);
        reserved.Freeze(batch);

        // Mutate live origin, region and settings after freezing quote.
        eastOrigin.UpdateDisplayName("نام تغییریافته");
        eastRegion.UpdateDisplayName("منطقه تغییریافته");
        eastSetting.Update(ShippingCostMode.Fixed, 999m, null, ShippingPackagingMode.Manual, 99m,
            ShippingCollectionType.PostexDropOff, "IR_POST", "PRIORITY");

        var userAccount = Account.CreateUserAccount(batch.BuyerId, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, batch.BuyerId, FinancialScope.TarheElahi);
        wallet.Credit(5000m, ByeMoney.Domain.Modules.Wallet.Ledgers.LedgerBalanceType.Regular);
        var systemAccount = Account.CreateSystemAccount(FinancialScope.TarheElahi);
        batch.BeginFinalizing(quoteVersion);
        var payments = CartPayment.ApplyBatch(
            batch, quoteVersion, new ByeMoney.Application.Modules.Wallet.DTOs.ProvisionedUserWallet(userAccount, wallet),
            systemAccount, 10m);

        var eastOrder = payments.Single(x => x.Order!.ShippingOriginId == "tehran-east").Order!;
        var westOrder = payments.Single(x => x.Order!.ShippingOriginId == "tehran-west").Order!;

        Assert.Equal("انبار شرق تهران", eastOrder.ShippingOriginLabel);
        Assert.Equal(175m, eastOrder.ShippingAmountInNoor);
        Assert.Equal(25m, eastOrder.PackagingAmountInNoor);
        Assert.True(eastOrder.RequestPostexPackaging);
        Assert.Null(eastOrder.ShippingOriginCityId);
        Assert.Equal("شرق", eastOrder.ShippingSnapshot!.RegionDisplayName);
        Assert.Equal("خیابان پیروزی ۱۰", eastOrder.ShippingSnapshot.Sender.Address);
        Assert.Equal(ShippingCollectionType.PickUp, eastOrder.ShippingSnapshot.CollectionType);
        Assert.Equal(ShippingCostMode.Postex, eastOrder.ShippingSnapshot.ConfiguredCostMode);
        Assert.Equal(ShippingCostMode.Fixed, eastOrder.ShippingSnapshot.AppliedCostMode);
        Assert.Equal(ShippingPackagingMode.Postex, eastOrder.ShippingSnapshot.ConfiguredPackagingMode);
        Assert.Equal(ShippingPackagingMode.Manual, eastOrder.ShippingSnapshot.AppliedPackagingMode);
        Assert.True(eastOrder.ShippingSnapshot.UsedFallback);
        Assert.Equal(PostexQuoteErrorCodes.Timeout, eastOrder.ShippingSnapshot.FallbackReason);

        Assert.Equal("انبار غرب تهران", westOrder.ShippingOriginLabel);
        Assert.Equal(100m, westOrder.ShippingAmountInNoor);
        Assert.Equal(10m, westOrder.PackagingAmountInNoor);
        Assert.False(westOrder.RequestPostexPackaging);
        Assert.Null(westOrder.ShippingOriginCityId);
        Assert.Equal("غرب", westOrder.ShippingSnapshot!.RegionDisplayName);
        Assert.Equal("خیابان آزادی ۲۰", westOrder.ShippingSnapshot.Sender.Address);
        Assert.Equal(ShippingCollectionType.CourierDropOff, westOrder.ShippingSnapshot.CollectionType);
        Assert.Equal("PRIORITY", westOrder.ShippingSnapshot.ServiceType);
        Assert.False(westOrder.ShippingSnapshot.UsedFallback);
    }

    [Fact]
    public async Task InactiveRegionStopsPrepareBeforeCallingPostex()
    {
        var facts = new Mock<ICartFactsClient>(MockBehavior.Strict);
        var postex = new Mock<IPostexQuoteClient>(MockBehavior.Strict);
        var settings = new Mock<ISystemSettingRepository>(MockBehavior.Strict);
        var origins = new Mock<IShippingOriginStore>(MockBehavior.Strict);

        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال", isActive: false);
        var origin = ShippingOrigin.Create(
            ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر",
            region, CreateSender(573, "رامسر", "خیابان مطهری ۱۲"), isActive: false);
        var setting = ShippingOriginSetting.Create(
            origin.Id, ShippingCostMode.Postex, 100m,
            ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS");

        origins.Setup(x => x.GetOriginBySlugForSellerAsync("ramsar", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(origin);
        origins.Setup(x => x.GetOriginSettingAsync(origin.Id, It.IsAny<CancellationToken>())).ReturnsAsync(setting);
        origins.Setup(x => x.GetRegionByIdAsync(region.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(region);

        var cart = Cart.Create(
            Guid.NewGuid(), Guid.NewGuid(), "buyer-1",
            [new CartItemInput("p1", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi, true);
        var item = new CartFactsLine(ProductItemType.Product, "p1", null, "کالا", 1, 500, 0, 0, 500,
            Parcel: new(400, 10, 10, 15, false, 4));
        facts.Setup(x => x.PrepareSingleAsync(It.IsAny<CartFactsPrepareRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartFactsPrepareResponse>.Success(new(
                "facts-v1", cart.ReservationId, cart.ReservationId, "buyer-1", "reserved", cart.ExpiresAtUtc,
                null, BuyerAddress.Version, BuyerAddress, "259", "ramsar", "رامسر", [item], new(500, 0, 0, 500, 500))));

        var pricing = new FactsCheckoutPricing(
            facts.Object, new ShippingQuoteService(postex.Object, settings.Object),
            origins.Object, settings.Object, NullLogger<FactsCheckoutPricing>.Instance);

        var result = await pricing.PrepareSingleAsync(cart, cart.FactsSelection!, default);

        Assert.True(result.IsFailure);
        Assert.Equal(ShippingQuoteErrorCodes.InvalidOriginSetting, result.ErrorCode);
        postex.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CreateShipmentUsesFrozenSnapshotWithoutLiveOriginCollectionOrCityLookups()
    {
        var buyerId = Guid.NewGuid();
        var cartId = Guid.NewGuid();
        var purchase = PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(), cartId, new UserId(buyerId), "prod-1", "روغن زرد", 1, 500m, 500m,
            FinancialScope.TarheElahi, new ParcelFacts(500, 10, 10, 15, 5000L, false, 4));
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "east", "شرق");
        var sender = CreateSender(1, "تهران", "خیابان پیروزی پلاک ۱۰", "09121110001", "02177000001", 35.69, 51.48);
        var setting = ShippingOriginSetting.Create(
            ShippingOriginId.New(), ShippingCostMode.Postex, 150m,
            ShippingPackagingMode.Postex, ShippingCollectionType.PickUp, "IR_POST", "EXPRESS");
        var snapshot = CartShippingSnapshot.Create(
            region, 259, sender, setting,
            ShippingCostMode.Postex, ShippingPackagingMode.Postex,
            isFreeShipping: false, baseShippingAmountInNoor: 150m,
            usedFallback: false, fallbackReason: null);

        var deliveryStore = new Mock<IPhysicalDeliveryStore>(MockBehavior.Strict);
        deliveryStore.Setup(x => x.FindCartOwnerAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PhysicalPurchaseOwner(buyerId, cartId));
        deliveryStore.Setup(x => x.GetPurchasesAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync([purchase]);
        deliveryStore.Setup(x => x.GetCartShippingAddressAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(BuyerAddress);
        deliveryStore.Setup(x => x.GetCartShippingOriginIdAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync("tehran-east");
        deliveryStore.Setup(x => x.GetCartShippingSnapshotAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(snapshot);
        deliveryStore.Setup(x => x.GetCartRequestPostexPackagingAsync(cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        deliveryStore.Setup(x => x.IsProviderParcelAssignedToAnotherCartAsync(
                PhysicalProductPurchase.PostexProvider, "P-100", cartId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        deliveryStore.Setup(x => x.ExecuteLockedAsync(buyerId, cartId, It.IsAny<Func<Task<It.IsAnyType>>>(), It.IsAny<CancellationToken>()));

        var repository = new Mock<IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId>>();
        var unitOfWork = new Mock<IUnitOfWork>();
        var originCities = new Mock<IShippingOriginCityReader>(MockBehavior.Strict);
        var collectionReader = new Mock<IShippingCollectionReader>(MockBehavior.Strict);
        var cityCodes = new Mock<IDeliveryCityCodeReader>(MockBehavior.Strict);

        var httpHandler = new RecordingShipmentHandler();
        var postexOptions = new PostexOptions
        {
            Enabled = true,
            ApiKey = "test-key",
            Origins = new Dictionary<string, PostexSenderOptions>(StringComparer.OrdinalIgnoreCase)
        };
        var shipmentClient = new PostexShipmentClient(
            new HttpClient(httpHandler) { BaseAddress = new Uri("https://postex.test/") },
            postexOptions,
            cityCodes.Object);

        var lockedStore = new InlineLockedDeliveryStore(deliveryStore.Object);
        var handler = new CreatePhysicalShipmentCommandHandler(
            repository.Object,
            lockedStore,
            [shipmentClient],
            unitOfWork.Object,
            originCities.Object,
            collectionReader.Object);

        var result = await handler.Handle(new CreatePhysicalShipmentCommand(cartId, PhysicalProductPurchase.PostexProvider), default);

        Assert.Equal("Created", result.Outcome);
        Assert.Equal("202020202020", result.TrackingCode);
        originCities.VerifyNoOtherCalls();
        collectionReader.VerifyNoOtherCalls();
        cityCodes.VerifyNoOtherCalls();

        Assert.NotNull(httpHandler.LastPostBody);
        using var json = JsonDocument.Parse(httpHandler.LastPostBody!);
        var root = json.RootElement;
        Assert.Equal("pick_up", root.GetProperty("collection_type").GetString());
        var parcel = root.GetProperty("parcels")[0];
        var fromLoc = parcel.GetProperty("from").GetProperty("location");
        var fromContact = parcel.GetProperty("from").GetProperty("contact");
        var toLoc = parcel.GetProperty("to").GetProperty("location");
        var added = parcel.GetProperty("added_service");
        Assert.Equal(1, fromLoc.GetProperty("city_id").GetInt32());
        Assert.Equal("خیابان پیروزی پلاک ۱۰", fromLoc.GetProperty("address").GetString());
        Assert.Equal("09121110001", fromContact.GetProperty("mobile_no").GetString());
        Assert.Equal(35.69, fromLoc.GetProperty("lat").GetDouble());
        Assert.Equal(259, toLoc.GetProperty("city_id").GetInt32());
        Assert.True(added.GetProperty("request_packaging").GetBoolean());
    }

    [Fact]
    public async Task PostexShipmentClientRetryWithFrozenSnapshotReturnsExistingWithoutDuplicatePost()
    {
        var cityCodes = new Mock<IDeliveryCityCodeReader>(MockBehavior.Strict);
        var httpHandler = new RecordingShipmentHandler { ExistingParcel = true };
        var client = new PostexShipmentClient(
            new HttpClient(httpHandler) { BaseAddress = new Uri("https://postex.test/") },
            new PostexOptions { Enabled = true, ApiKey = "test-key" },
            cityCodes.Object);

        var request = new ShipmentCreateRequest(
            new ShipmentParty("علی رضایی", "09123334455", null, null, null, "خیابان احمدآباد", "مشهد", "خراسان رضوی", "9187654321", "city-doc-1"),
            new ShipmentParcelDetails("BM-abc", [new ShipmentParcelItem("روغن", 1, 500, 5000L)], 4, 10, 10, 15, 500, 5000L, false),
            OriginId: "tehran-east",
            CollectionType: "courier_drop_off",
            CourierCode: "IR_POST",
            ServiceType: "EXPRESS",
            RequestPackaging: false,
            Sender: new ShipmentSenderSnapshot("علی", "فرستنده", "09121110001", "02177000001", null, null, "خیابان پیروزی ۱۰", 1, "تهران", null, null, null),
            DestinationCityCode: 259);

        var result = await client.CreateOrGetParcelAsync(request, default);

        Assert.Equal(ShipmentCreateOutcome.AlreadyExists, result.Outcome);
        Assert.Null(httpHandler.LastPostBody);
        Assert.Single(httpHandler.Paths);
        cityCodes.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PostexShipmentClientRejectsInvalidFrozenDestinationOrSampleSender()
    {
        var cityCodes = new Mock<IDeliveryCityCodeReader>(MockBehavior.Strict);
        var httpHandler = new RecordingShipmentHandler();
        var client = new PostexShipmentClient(
            new HttpClient(httpHandler) { BaseAddress = new Uri("https://postex.test/") },
            new PostexOptions { Enabled = true, ApiKey = "test-key" },
            cityCodes.Object);

        var badDestination = new ShipmentCreateRequest(
            new ShipmentParty("علی رضایی", "09123334455", null, null, null, "خیابان احمدآباد", "مشهد", "خراسان رضوی", "9187654321", "city-doc-1"),
            new ShipmentParcelDetails("BM-abc", [new ShipmentParcelItem("روغن", 1, 500, 5000L)], 4, 10, 10, 15, 500, 5000L, false),
            OriginId: "tehran-east",
            CollectionType: "courier_drop_off",
            Sender: new ShipmentSenderSnapshot("علی", "فرستنده", "09121110001", "02177000001", null, null, "خیابان پیروزی ۱۰", 1, "تهران", null, null, null),
            DestinationCityCode: 0);

        var badDestResult = await client.CreateOrGetParcelAsync(badDestination, default);
        Assert.Equal(ShipmentCreateOutcome.Failed, badDestResult.Outcome);
        Assert.Null(httpHandler.LastPostBody);

        var sampleSender = badDestination with
        {
            Sender = new ShipmentSenderSnapshot("علی", "فرستنده", "09121110001", "02177000001", null, null, "تبریز", 1, "تبریز", null, null, null),
            DestinationCityCode = 259
        };
        var sampleResult = await client.CreateOrGetParcelAsync(sampleSender, default);
        Assert.Equal(ShipmentCreateOutcome.Failed, sampleResult.Outcome);
        cityCodes.VerifyNoOtherCalls();
    }

    private static ShippingSenderProfile CreateSender(
        int cityId,
        string cityName,
        string address,
        string mobile = "09121111111",
        string phone = "02111111111",
        double? lat = null,
        double? lon = null) =>
        ShippingSenderProfile.Create("فرستنده", "آزمایشی", mobile, phone, address, cityId, cityName, lat: lat, lon: lon);

    private sealed class InlineLockedDeliveryStore(IPhysicalDeliveryStore inner) : IPhysicalDeliveryStore
    {
        public Task<PhysicalPurchaseOwner?> FindOwnerAsync(Guid purchaseId, CancellationToken ct) => inner.FindOwnerAsync(purchaseId, ct);
        public Task<PhysicalPurchaseOwner?> FindCartOwnerAsync(Guid cartId, CancellationToken ct) => inner.FindCartOwnerAsync(cartId, ct);
        public Task<IReadOnlyList<PhysicalProductPurchase>> GetPurchasesAsync(Guid cartId, CancellationToken ct) => inner.GetPurchasesAsync(cartId, ct);
        public Task<ShippingAddress?> GetCartShippingAddressAsync(Guid cartId, CancellationToken ct) => inner.GetCartShippingAddressAsync(cartId, ct);
        public Task<string?> GetCartShippingOriginIdAsync(Guid cartId, CancellationToken ct) => inner.GetCartShippingOriginIdAsync(cartId, ct);
        public Task<int?> GetCartShippingOriginCityIdAsync(Guid cartId, CancellationToken ct) => inner.GetCartShippingOriginCityIdAsync(cartId, ct);
        public Task<bool> GetCartRequestPostexPackagingAsync(Guid cartId, CancellationToken ct) => inner.GetCartRequestPostexPackagingAsync(cartId, ct);
        public Task<CartShippingSnapshot?> GetCartShippingSnapshotAsync(Guid cartId, CancellationToken ct) => inner.GetCartShippingSnapshotAsync(cartId, ct);
        public Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetShippedAsync(DateTime shippedAtOrBeforeUtc, IReadOnlyCollection<string> providers, int limit, bool excludeOpenCarrierAlerts, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PhysicalDeliveryCandidate>>([]);
        public Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetPreparingWithCarrierReferenceAsync(IReadOnlyCollection<string> providers, int limit, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<PhysicalDeliveryCandidate>>([]);
        public Task<bool> IsProviderParcelAssignedToAnotherCartAsync(string provider, string providerParcelId, Guid cartId, CancellationToken ct) =>
            inner.IsProviderParcelAssignedToAnotherCartAsync(provider, providerParcelId, cartId, ct);
        public Task<T> ExecuteLockedAsync<T>(Guid buyerId, Guid cartId, Func<Task<T>> work, CancellationToken ct) => work();
        public Task RecordActualCarrierCostAsync(Guid cartId, decimal? actualCostIrr, string? currency, DateTime recordedAtUtc, CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class RecordingShipmentHandler : HttpMessageHandler
    {
        private bool _created;
        public List<string> Paths { get; } = [];
        public string? LastPostBody { get; private set; }
        public bool ExistingParcel { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            Paths.Add(path);

            if (request.Method == HttpMethod.Get)
            {
                if (!ExistingParcel && !_created)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }

                var json = """{"parcel_no":"P-100","tracking_number":"202020202020","status_name":"Created"}""";
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                };
            }

            LastPostBody = await request.Content!.ReadAsStringAsync(ct);
            _created = true;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"result":[{"isSuccess":true}]}""", Encoding.UTF8, "application/json")
            };
        }
    }
}
