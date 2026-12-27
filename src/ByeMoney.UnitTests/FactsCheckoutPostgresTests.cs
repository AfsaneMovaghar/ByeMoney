using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace ByeMoney.UnitTests;

public sealed partial class CartPostgresTests
{
    [CartPostgresFact]
    public async Task FactsReservationRecoversTypedSelectionAndZeroGoodsPayShippingOnly()
    {
        CartItemInput[] selection = [new("product", ProductItemType.Product), new("chapter", ProductItemType.CourseChapter)];
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, selection, "FREE",
            FinancialScope.TarheElahi, true);
        Assert.True((await Store.CreateAsync(cart, default)).IsSuccess);
        var pending = await Store.GetPendingAsync(default);
        var recovery = Assert.Single(pending, x => x.Id == cart.Id);
        Assert.Equal(selection, recovery.FactsSelection);
        Assert.Equal(cart.ReservationId, recovery.ReservationId);

        var address = new ShippingAddress("v1", "province", "city", "1234567890", "street",
            "receiver", "09121111111", "city-id");
        var ready = await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value,
            [new("product", "product", 100, 0, 100, 0, ProductItemType.Product,
                Parcel: new(300, 10, 10, 15, 0, false, 4)),
             new("chapter", "chapter", 50, 50, 0, 0, ProductItemType.CourseChapter, "parent")],
            25m, "fixed", address, "west", "west", null, 5m, null, false, cart.ReservationId, default);

        Assert.Equal(CartStatus.Ready, ready.Status);
        Assert.Equal(25m, ready.Total);
        await Store.FailPreparingAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default);
        Assert.Equal(CartStatus.Ready, (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Status);
        var stale = await Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default, Guid.NewGuid());
        Assert.Equal(CartErrorCodes.StaleQuote, stale.ErrorCode);
        // شناسه رزرو اولیه از قبل در اختیار خریدار است؛ مبلغ هم باید تایید شده باشد.
        Assert.Equal(cart.Id, cart.ReservationId);
        using (var serviceScope = _provider.CreateScope())
        {
            var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
            Assert.Equal(CartErrorCodes.StaleQuote, (await service.PurchaseAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 0m)).ErrorCode);
            Assert.Equal(CartErrorCodes.StaleQuote, (await service.TopUpAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 0m)).ErrorCode);
        }
        Assert.Equal(CartErrorCodes.StaleQuote, (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).ErrorCode);
        Assert.Equal(CartErrorCodes.StaleQuote, (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default, null, 0m)).ErrorCode);
        Assert.Equal(CartErrorCodes.StaleQuote, (await Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default, cart.ReservationId)).ErrorCode);
        Assert.Equal(CartErrorCodes.StaleQuote, (await Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default, cart.ReservationId, 0m)).ErrorCode);
        Assert.Equal(CartStatus.Ready, (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Status);
        Assert.Empty(await TopUpIdsOfCartAsync(cart.Id));
        Assert.Equal(1000m, (await Financials()).Balance);

        Assert.True((await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default, null, 25m)).IsSuccess);
        Assert.True((await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default, null, 25m)).IsSuccess);

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var physical = await db.Set<PhysicalProductPurchase>().AsNoTracking().SingleAsync(x => x.CartId == cart.Id);
        Assert.Equal(0, physical.Parcel!.DeclaredValueIrr);
        var wallet = await db.Set<ByeMoney.Domain.Modules.Wallet.Wallets.Wallet>().AsNoTracking()
            .SingleAsync(x => x.UserId == _buyer.Id && x.ScopeId == FinancialScope.TarheElahi);
        Assert.Equal(975m, wallet.TotalBalance);
    }

    [CartPostgresFact]
    public async Task ShippingSnapshotRoundTripsAsStringEnumJsonbAndRemainsImmutable()
    {
        ShippingRegion region;
        string originalRegionName;
        var originSlug = $"te-{Guid.NewGuid():N}"[..16];
        var sender = ShippingSenderProfile.Create(
            "فرستنده", "اصلی", "09121110001", "02177000001", "خیابان پیروزی ۱۰", 1, "تهران", lat: 35.69, lon: 51.48);
        ShippingOrigin origin;
        ShippingOriginSetting setting;

        using (var seedScope = _provider.CreateScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            region = await seedDb.Set<ShippingRegion>()
                .SingleAsync(x => x.SellerId == FinancialScope.TarheElahi && x.Code == "east");
            originalRegionName = region.DisplayName;
            origin = ShippingOrigin.Create(
                ShippingOriginId.New(), originSlug, FinancialScope.TarheElahi, "انبار شرق تهران", region, sender, true);
            setting = ShippingOriginSetting.Create(
                origin.Id, ShippingCostMode.Postex, 120m,
                ShippingPackagingMode.Postex, ShippingCollectionType.PickUp, "IR_POST", "EXPRESS",
                packagingAmountInNoor: 15m);
            seedDb.Add(origin);
            seedDb.Add(setting);
            await seedDb.SaveChangesAsync();
        }

        var snapshot = CartShippingSnapshot.Create(
            region, 259, sender, setting,
            ShippingCostMode.Fixed, ShippingPackagingMode.Manual,
            isFreeShipping: false, baseShippingAmountInNoor: 120m,
            usedFallback: true, fallbackReason: "POSTEX_TIMEOUT");
        var cart = Cart.Create(
            Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId,
            [new("prod-snap", ProductItemType.Product)], null, FinancialScope.TarheElahi, true);
        Assert.True((await Store.CreateAsync(cart, default)).IsSuccess);
        var address = new ShippingAddress("v1", "خراسان رضوی", "مشهد", "1234567890", "street", "receiver", "09121111111", "city-id");
        await Store.SetQuoteAsync(
            cart.Id, _buyer.Id.Value,
            [new("prod-snap", "روغن زرد", 200m, 0m, 0m, 200m, ProductItemType.Product,
                Parcel: new(400, 10, 10, 15, 2000L, false, 4))],
            shippingAmountInNoor: 135m,
            shippingRuleLabel: "نرخ جایگزین",
            shippingAddress: address,
            shippingOriginId: origin.OriginId,
            shippingOriginLabel: origin.DisplayName,
            shippingOriginCityId: null,
            packagingAmountInNoor: 15m,
            estimatedCarrierCostIrr: null,
            requestPostexPackaging: true,
            shippingSnapshot: snapshot,
            reservationId: cart.ReservationId,
            ct: default);

        Assert.True((await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default, null, 335m)).IsSuccess);

        using (var mutateScope = _provider.CreateScope())
        {
            var mutateDb = mutateScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var liveRegion = await mutateDb.Set<ShippingRegion>().SingleAsync(x => x.Id == region.Id);
            var liveOrigin = await mutateDb.Set<ShippingOrigin>().SingleAsync(x => x.Id == origin.Id);
            var liveSetting = await mutateDb.Set<ShippingOriginSetting>().SingleAsync(x => x.Id == origin.Id);
            liveRegion.UpdateDisplayName("منطقه جدید");
            liveOrigin.UpdateDisplayName("نام جدید انبار");
            liveSetting.Update(ShippingCostMode.Fixed, 500m, null, ShippingPackagingMode.Manual, 50m,
                ShippingCollectionType.CourierDropOff, "IR_POST", "PRIORITY");
            await mutateDb.SaveChangesAsync();
        }

        using var verifyScope = _provider.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var deliveryStore = new ByeMoney.Infrastructure.Modules.Purchases.Persistence.PhysicalDeliveryStore(db);
        var loadedCart = await db.Set<Cart>().AsNoTracking().SingleAsync(x => x.Id == cart.Id);
        var loadedSnapshot = await deliveryStore.GetCartShippingSnapshotAsync(cart.Id, default);
        var rawJson = await db.Database
            .SqlQueryRaw<string>("""SELECT "ShippingSnapshot"::text AS "Value" FROM "Carts" WHERE "Id" = {0}""", cart.Id)
            .SingleAsync();

        Assert.Equal("انبار شرق تهران", loadedCart.ShippingOriginLabel);
        Assert.Equal(135m, loadedCart.ShippingAmountInNoor);
        Assert.Null(loadedCart.ShippingOriginCityId);
        Assert.NotNull(loadedSnapshot);
        Assert.Equal(originalRegionName, loadedSnapshot!.RegionDisplayName);
        Assert.Equal(259, loadedSnapshot.DestinationCityCode);
        Assert.Equal(1, loadedSnapshot.Sender.CityId);
        Assert.Equal(ShippingCollectionType.PickUp, loadedSnapshot.CollectionType);
        Assert.Equal("EXPRESS", loadedSnapshot.ServiceType);
        Assert.Equal(120m, loadedSnapshot.BaseShippingAmountInNoor);
        Assert.True(loadedSnapshot.UsedFallback);
        Assert.Equal("POSTEX_TIMEOUT", loadedSnapshot.FallbackReason);
        Assert.Contains("\"CollectionType\": \"PickUp\"", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"ConfiguredCostMode\": \"Postex\"", rawJson, StringComparison.Ordinal);
        Assert.Contains("\"AppliedCostMode\": \"Fixed\"", rawJson, StringComparison.Ordinal);

        // Restore seeded region display name for subsequent tests.
        using var restoreScope = _provider.CreateScope();
        var restoreDb = restoreScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var regionToRestore = await restoreDb.Set<ShippingRegion>().SingleAsync(x => x.Id == region.Id);
        regionToRestore.UpdateDisplayName(originalRegionName);
        await restoreDb.SaveChangesAsync();
    }

    [CartPostgresFact]
    public async Task FactsTopUpRequiresAcceptedTotalAndRecoveryUsesFrozenPrice()
    {
        CartItemInput[] selection = [new("course", ProductItemType.Course)];
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, selection, null,
            FinancialScope.TarheElahi, true);
        Assert.True((await Store.CreateAsync(cart, default)).IsSuccess);
        cart = await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value,
            [new("course", "course", 1169, 0, 0, 1169, ProductItemType.Course)],
            cart.ReservationId, default);
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        Assert.Equal(CartErrorCodes.StaleQuote, (await service.TopUpAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 1168m)).ErrorCode);
        Assert.Equal(CartErrorCodes.StaleQuote, (await service.TopUpAsync(_buyer.Id.Value, cart.Id, default, null, 1169m)).ErrorCode);
        Assert.Empty(await TopUpIdsOfCartAsync(cart.Id));

        var topUp = await service.TopUpAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 1169m);
        Assert.True(topUp.IsSuccess);
        Assert.Equal(CartErrorCodes.StaleQuote, (await service.TopUpAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 1168m)).ErrorCode);
        var retry = await service.TopUpAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 1169m);
        Assert.True(retry.IsSuccess);
        Assert.Equal(topUp.Value.TopUpRequestId, retry.Value.TopUpRequestId);
        Assert.Single(await TopUpIdsOfCartAsync(cart.Id));

        cart = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        await ConfirmTopUp(cart);
        await service.ProcessAsync(cart, default);
        await service.ProcessAsync(cart, default);
        var result = await service.GetAsync(_buyer.Id.Value, cart.Id, default);
        Assert.Equal("Paid", result.Value.Status);
        Assert.Equal(1169m, result.Value.PriceInNoor);
        Assert.Equal((0m, 1, 1169m, 0m), await Financials());
    }

    [CartPostgresFact]
    public async Task FactsPaymentAcceptsExplicitZeroAmountButNotMissingAmount()
    {
        CartItemInput[] selection = [new("course", ProductItemType.Course)];
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, selection, "FREE",
            FinancialScope.TarheElahi, true);
        Assert.True((await Store.CreateAsync(cart, default)).IsSuccess);
        cart = await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value,
            [new("course", "course", 100, 0, 100, 0, ProductItemType.Course)],
            cart.ReservationId, default);

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        Assert.Equal(CartErrorCodes.StaleQuote, (await service.PurchaseAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId)).ErrorCode);
        Assert.True((await service.PurchaseAsync(_buyer.Id.Value, cart.Id, default, cart.ReservationId, 0m)).IsSuccess);
        Assert.Equal((1000m, 1, 0m, 0m), await Financials());
    }

    [CartPostgresFact]
    public async Task PostexFallbackAlongsideOnlinePostexSettlesWalletAndRecoversWithoutMutatingPaidOrder()
    {
        var fallbackSlug = $"fb-{Guid.NewGuid():N}"[..16];
        var onlineSlug = $"on-{Guid.NewGuid():N}"[..16];
        ShippingOrigin fallbackOrigin;
        ShippingOrigin onlineOrigin;

        using (var seedScope = _provider.CreateScope())
        {
            var seedDb = seedScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var region = await seedDb.Set<ShippingRegion>()
                .SingleAsync(x => x.SellerId == FinancialScope.TarheElahi && x.Code == "east");
            fallbackOrigin = ShippingOrigin.Create(
                ShippingOriginId.New(), fallbackSlug, FinancialScope.TarheElahi, "انبار اضطراری", region,
                ShippingSenderProfile.Create("علی", "فرستنده", "09121110001", "02177000001", "خیابان پیروزی ۱۰", 101, "تهران"), true);
            onlineOrigin = ShippingOrigin.Create(
                ShippingOriginId.New(), onlineSlug, FinancialScope.TarheElahi, "انبار آنلاین", region,
                ShippingSenderProfile.Create("رضا", "فرستنده", "09121110002", "02166000002", "خیابان آزادی ۲۰", 202, "مشهد"), true);
            seedDb.Add(fallbackOrigin);
            seedDb.Add(onlineOrigin);
            seedDb.Add(ShippingOriginSetting.Create(
                fallbackOrigin.Id, ShippingCostMode.Postex, 20m,
                ShippingPackagingMode.Postex, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS",
                packagingAmountInNoor: 5m));
            seedDb.Add(ShippingOriginSetting.Create(
                onlineOrigin.Id, ShippingCostMode.Postex, 30m,
                ShippingPackagingMode.Manual, ShippingCollectionType.CourierDropOff, "IR_POST", "EXPRESS",
                packagingAmountInNoor: 4m));
            await seedDb.SaveChangesAsync();
            await seedScope.ServiceProvider
                .GetRequiredService<ByeMoney.Application.Modules.Settings.Interfaces.ISystemSettingRepository>()
                .SetValueAsync("ConversionRate:RialToNoor", "10");
        }

        var fallbackFailing = true;
        var postexHandler = new ScriptedPostexHandler(body =>
        {
            if (body.Contains("\"from_city_code\":101", StringComparison.Ordinal) && fallbackFailing)
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable)
                {
                    Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
                };
            }

            var totalCostIrr = body.Contains("\"from_city_code\":101", StringComparison.Ordinal) ? 120 : 100;
            var vasIrr = body.Contains("\"from_city_code\":101", StringComparison.Ordinal) ? 20 : 0;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(
                    "{\"total_cost\":" + totalCostIrr + ",\"value_added_service_price\":" + vasIrr + ",\"excluded_services\":{}}",
                    System.Text.Encoding.UTF8,
                    "application/json")
            };
        });
        var postexClient = new ByeMoney.Infrastructure.Modules.PostexIntegration.Clients.PostexQuoteClient(
            new HttpClient(postexHandler) { BaseAddress = new Uri("https://postex.test/") },
            new ByeMoney.Infrastructure.Modules.PostexIntegration.PostexOptions { Enabled = true, ApiKey = "test-key" });

        var address = new ShippingAddress("v1", "تهران", "تهران", "1234567890", "خیابان ولیعصر", "خریدار", "09123334455", "city-id");
        var p1 = new ByeMoney.Application.Modules.Purchases.Carts.DTOs.CartFactsLine(
            ProductItemType.Product, "p1", null, "کالای یک", 1, 100m, 0m, 0m, 100m, Parcel: new(400, 10, 10, 15, false, 4));
        var p2 = new ByeMoney.Application.Modules.Purchases.Carts.DTOs.CartFactsLine(
            ProductItemType.Product, "p2", null, "کالای دو", 1, 100m, 0m, 0m, 100m, Parcel: new(400, 10, 10, 15, false, 4));
        var g1 = new ByeMoney.Application.Modules.Purchases.Carts.DTOs.CartFactsGroup(
            $"origin:{fallbackSlug}", Guid.NewGuid(), fallbackSlug, fallbackOrigin.DisplayName, [p1], new(100m, 0m, 0m, 100m, 100m));
        var g2 = new ByeMoney.Application.Modules.Purchases.Carts.DTOs.CartFactsGroup(
            $"origin:{onlineSlug}", Guid.NewGuid(), onlineSlug, onlineOrigin.DisplayName, [p2], new(100m, 0m, 0m, 100m, 100m));

        var batch = CheckoutBatch.Create(
            Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, FinancialScope.TarheElahi,
            [new("p1", ProductItemType.Product), new("p2", ProductItemType.Product)], null, true);
        var quoteVersion = Guid.NewGuid();
        var factsClient = new Moq.Mock<ByeMoney.Application.Modules.Purchases.Carts.Interfaces.ICartFactsClient>(Moq.MockBehavior.Strict);
        factsClient.Setup(x => x.PrepareBatchAsync(Moq.It.IsAny<ByeMoney.Application.Modules.Purchases.Carts.DTOs.BatchCartFactsPrepareRequest>(), Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(ByeMoney.Domain.Common.Generic.Result<ByeMoney.Application.Modules.Purchases.Carts.DTOs.BatchCartFactsPrepareResponse>.Success(
                new("batch-facts-v1", batch.Id, _buyer.ExternalUserId, "reserved", quoteVersion, batch.ExpiresAtUtc,
                    null, address.Version, address, "259", [g1, g2], new(200m, 0m, 0m, 200m, 200m))));

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var originStore = scope.ServiceProvider.GetRequiredService<ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces.IShippingOriginStore>();
        var settingsRepo = scope.ServiceProvider.GetRequiredService<ByeMoney.Application.Modules.Settings.Interfaces.ISystemSettingRepository>();
        var batchStore = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
        var batchTx = scope.ServiceProvider.GetRequiredService<IBatchTransaction>();
        var quoteService = new ShippingQuoteService(postexClient, settingsRepo);
        var pricing = new FactsCheckoutPricing(
            factsClient.Object, quoteService, originStore, settingsRepo,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<FactsCheckoutPricing>.Instance);

        var created = await batchStore.CreateAsync(batch, default);
        Assert.True(created.IsSuccess);
        var persisted = (await batchStore.FindAsync(batch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!.Batch;
        factsClient.Setup(x => x.PrepareBatchAsync(Moq.It.IsAny<ByeMoney.Application.Modules.Purchases.Carts.DTOs.BatchCartFactsPrepareRequest>(), Moq.It.IsAny<CancellationToken>()))
            .ReturnsAsync(ByeMoney.Domain.Common.Generic.Result<ByeMoney.Application.Modules.Purchases.Carts.DTOs.BatchCartFactsPrepareResponse>.Success(
                new("batch-facts-v1", persisted.Id, _buyer.ExternalUserId, "reserved", quoteVersion, persisted.ExpiresAtUtc,
                    null, address.Version, address, "259", [g1, g2], new(200m, 0m, 0m, 200m, 200m))));
        var reserved = await pricing.PrepareBatchAsync(persisted, default);
        await batchTx.Run(persisted, reserved.Freeze, default);
        var readyBatch = (await batchStore.FindAsync(batch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!.Batch;
        await batchTx.Pay(readyBatch, BatchSettlement.Apply, default);
        var finalizingBatch = (await batchStore.FindAsync(batch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!.Batch;
        Assert.Equal(CheckoutBatchStatus.Finalizing, finalizingBatch.Status);
        await batchTx.Pay(finalizingBatch, BatchSettlement.Apply, default);
        var paidBatch = (await batchStore.FindAsync(batch.Id, _buyer.Id.Value, FinancialScope.TarheElahi, default))!.Batch;
        Assert.Equal(CheckoutBatchStatus.Paid, paidBatch.Status);

        // fallback: 100 + 20 + 5 = 125; online: 100 + ceil(100/10) + 4 = 114; total = 239
        var loaded = await db.Set<Cart>().AsNoTracking()
            .Where(x => x.CheckoutBatchId == batch.Id)
            .ToListAsync();
        var fallbackOrder = Assert.Single(loaded, x => x.ShippingOriginId == fallbackSlug);
        var onlineOrder = Assert.Single(loaded, x => x.ShippingOriginId == onlineSlug);

        Assert.Equal(25m, fallbackOrder.ShippingAmountInNoor);
        Assert.Equal(5m, fallbackOrder.PackagingAmountInNoor);
        Assert.True(fallbackOrder.RequestPostexPackaging);
        Assert.Null(fallbackOrder.EstimatedCarrierCostIrr);
        Assert.True(fallbackOrder.ShippingSnapshot!.UsedFallback);
        Assert.Equal(ByeMoney.Application.Modules.Purchases.Carts.Interfaces.PostexQuoteErrorCodes.ServiceUnavailable, fallbackOrder.ShippingSnapshot.FallbackReason);
        Assert.Equal(ShippingPackagingMode.Postex, fallbackOrder.ShippingSnapshot.ConfiguredPackagingMode);
        Assert.Equal(ShippingPackagingMode.Manual, fallbackOrder.ShippingSnapshot.AppliedPackagingMode);

        Assert.Equal(14m, onlineOrder.ShippingAmountInNoor);
        Assert.Equal(4m, onlineOrder.PackagingAmountInNoor);
        Assert.Equal(100m, onlineOrder.EstimatedCarrierCostIrr);
        Assert.False(onlineOrder.ShippingSnapshot!.UsedFallback);

        var wallet = await db.Set<ByeMoney.Domain.Modules.Wallet.Wallets.Wallet>().AsNoTracking()
            .SingleAsync(x => x.UserId == _buyer.Id && x.ScopeId == FinancialScope.TarheElahi);
        Assert.Equal(761m, wallet.TotalBalance);

        // پس از رفع قطعی، استعلام تازه خودکار آنلاین می‌شود و سفارش پرداخت‌شده تغییر نمی‌کند.
        fallbackFailing = false;
        var originEntity = await originStore.GetOriginBySlugForSellerAsync(fallbackSlug, FinancialScope.TarheElahi, default);
        var originSetting = await originStore.GetOriginSettingAsync(originEntity!.Id, default);
        var recoveredQuote = await quoteService.QuoteGroupAsync(g1, originEntity, originSetting, "259", default);
        Assert.True(recoveredQuote.IsSuccess);
        Assert.False(recoveredQuote.Value.UsedFallback);
        Assert.Null(recoveredQuote.Value.FallbackReason);
        Assert.Equal(12m, recoveredQuote.Value.ShippingAmountInNoor);
        Assert.Equal(120, recoveredQuote.Value.EstimatedCarrierCostIrr);

        var unchanged = await db.Set<Cart>().AsNoTracking().SingleAsync(x => x.Id == fallbackOrder.Id);
        Assert.Equal(25m, unchanged.ShippingAmountInNoor);
        Assert.True(unchanged.ShippingSnapshot!.UsedFallback);
    }

    private sealed class ScriptedPostexHandler(Func<string, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            responder(await request.Content!.ReadAsStringAsync(ct));
    }
}
