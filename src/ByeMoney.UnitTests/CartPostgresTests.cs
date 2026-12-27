using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Application;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using ByeMoney.Infrastructure;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed partial class CartPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "cart_test_" + Guid.NewGuid().ToString("N");
    private ServiceProvider _provider = null!;
    private string _adminConnection = null!;
    private readonly User _buyer = User.CreateInitial("cart-test-" + Guid.NewGuid().ToString("N"));
    private readonly Mock<ICartPricingClient> _pricing = new();
    private ICartStore Store => _provider.GetRequiredService<ICartStore>();
    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("BYEMONEY_CART_PG_TESTS") != "1") return;
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ByeMoney.sln"))) directory = directory.Parent;
        var configuration = new ConfigurationBuilder().SetBasePath(Path.Combine(directory!.FullName, "src", "ByeMoney.API"))
            .AddJsonFile("appsettings.json").AddJsonFile("appsettings.Development.json", optional: true).AddEnvironmentVariables().Build();
        _adminConnection = configuration.GetConnectionString("DefaultConnection")!;
        await using (var connection = new NpgsqlConnection(_adminConnection))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", connection);
            await command.ExecuteNonQueryAsync();
        }
        var builder = new NpgsqlConnectionStringBuilder(_adminConnection) { SearchPath = _schema, Pooling = false };
        var services = new ServiceCollection().AddLogging().AddApplicationServices().AddInfrastructureServices(configuration);
        services.AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(builder.ConnectionString,
            postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema)));
        services.AddSingleton(_pricing.Object);
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
        db.Add(_buyer); await db.SaveChangesAsync();
        var provisioning = scope.ServiceProvider.GetRequiredService<IUserWalletProvisioningService>();
        var wallet = await provisioning.GetOrCreateUserWalletAsync(_buyer.Id, FinancialScope.TarheElahi); wallet.Wallet.ApplyCredit(1000);
        await provisioning.GetOrCreateSystemAccountAsync(FinancialScope.TarheElahi); await db.SaveChangesAsync();
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());
    }
    public async Task DisposeAsync()
    {
        if (_provider is null) return;
        await _provider.DisposeAsync();
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        // نام schema فقط از GUID این آزمون ساخته شده است.
        await using var command = new NpgsqlCommand($"DROP SCHEMA \"{_schema}\" CASCADE", connection);
        await command.ExecuteNonQueryAsync();
    }
    private async Task<Cart> Ready(string[]? ids = null, bool free = false)
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ids ?? ["a", "b"], "OFF", FinancialScope.TarheElahi);
        (await Store.CreateAsync(cart, default)).IsSuccess.Should().BeTrue();
        return await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, cart.RequestedItemSignatures.Select((id, index) =>
            new CartQuoteItem(id, "دوره", 105, 0, free ? 105 : index == 0 ? 11 : 10, free ? 0 : index == 0 ? 94 : 95)).ToArray(), cart.ReservationId, default);
    }
    private async Task<(decimal Balance, int Purchases, decimal Debit, decimal Net)> Financials()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var wallet = await db.Set<Wallet>().SingleAsync(x => x.UserId == _buyer.Id);
        var ledger = await db.Set<LedgerEntry>().ToListAsync();
        return (wallet.WithdrawableBalance, await db.Set<CoursePurchase>().CountAsync(), -ledger.Where(x => x.Amount < 0 && x.ReferenceType == LedgerReferenceType.Purchase).Sum(x => x.Amount), ledger.Sum(x => x.Amount));
    }

    private async Task<Guid[]> TopUpIdsOfCartAsync(Guid cartId)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Set<TopUpRequest>().Where(x => x.CartId == cartId).Select(x => x.Id.Value).ToArrayAsync();
    }

    [CartPostgresFact]
    public async Task ChapterPaymentPersistsIdentityAndDebitsQuotedAllocationOnce()
    {
        var chapterId = Guid.NewGuid().ToString();
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [chapterId], null, FinancialScope.TarheElahi);
        await Store.CreateAsync(cart, default);
        cart = await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value,
            [new(chapterId, "فصل", 120, 0, 20, 100, ProductItemType.CourseChapter, "parent")],
            cart.ReservationId, default);

        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purchase = await db.Set<CoursePurchase>().AsNoTracking().SingleAsync();
        purchase.Snapshot.ItemType.Should().Be(ProductItemType.CourseChapter);
        purchase.Snapshot.ExternalProductId.Should().Be(chapterId);
        purchase.Snapshot.ExternalParentId.Should().Be("parent");
        purchase.Snapshot.PriceInNoorAtPurchaseTime.Should().Be(100);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Items.Single().ItemType
            .Should().Be(ProductItemType.CourseChapter);
        (await Financials()).Should().Be((900m, 1, 100m, 0m));
    }

    [CartPostgresFact]
    public async Task ParcelFactsArePersistedOnCartAndPhysicalPurchase()
    {
        const string productId = "book";
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput(productId, ProductItemType.Product, 2)], null, FinancialScope.TarheElahi);
        (await Store.CreateAsync(cart, default)).IsSuccess.Should().BeTrue();
        var parcel = new ParcelFacts(750, 15, 10, 20, 60_000_000, true, 5);
        cart = await Store.SetQuoteAsync(
            cart.Id,
            _buyer.Id.Value,
            [new CartQuoteItem(productId, "Book", 50, 0, 0, 100, ProductItemType.Product, null, 2, parcel)],
            cart.ReservationId,
            default);
        cart.Items.Single().Parcel.Should().Be(parcel);

        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purchase = await db.Set<PhysicalProductPurchase>().AsNoTracking().SingleAsync();
        purchase.Parcel.Should().Be(parcel);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Items.Single().Parcel.Should().Be(parcel);
    }

    [CartPostgresFact]
    public async Task ConcurrentCartsForSameChapterHaveOnlyOneFinancialEffect()
    {
        var chapterId = Guid.NewGuid().ToString();
        async Task<Cart> ChapterCart()
        {
            var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [chapterId], null, FinancialScope.TarheElahi);
            await Store.CreateAsync(cart, default);
            return await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value,
                [new(chapterId, "فصل", 100, 0, 0, 100, ProductItemType.CourseChapter, "parent")],
                cart.ReservationId, default);
        }

        var first = await ChapterCart();
        var duplicateActive = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [chapterId], null, FinancialScope.TarheElahi);
        var secondCreate = await Store.CreateAsync(duplicateActive, default);
        secondCreate.IsFailure.Should().BeTrue();
        secondCreate.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        var firstPay = await Store.PayAsync(first.Id, _buyer.Id.Value, first.ReservationId, default);
        firstPay.IsSuccess.Should().BeTrue();

        var second = await ChapterCart();
        var secondPay = await Store.PayAsync(second.Id, _buyer.Id.Value, second.ReservationId, default);
        secondPay.IsSuccess.Should().BeFalse();
        (await Financials()).Should().Be((900m, 1, 100m, 0m));

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var duplicate = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create(chapterId, "فصل", 100,
                itemType: ProductItemType.CourseChapter, externalParentId: "parent"), FinancialScope.TarheElahi);
        db.Add(duplicate);
        Func<Task> saveDuplicate = async () => await db.SaveChangesAsync();
        var failure = await saveDuplicate.Should().ThrowAsync<DbUpdateException>();
        failure.Which.InnerException.Should().BeOfType<PostgresException>()
            .Which.ConstraintName.Should().Be("IX_CoursePurchases_UserId_ExternalProductId");
    }

    [CartPostgresFact]
    public async Task OwningWholeCoursePreventsChapterDebit()
    {
        var parent = await Ready(["parent"]);
        (await Store.PayAsync(parent.Id, _buyer.Id.Value, parent.ReservationId, default)).IsSuccess.Should().BeTrue();
        var before = await Financials();
        var chapterId = Guid.NewGuid().ToString();
        var chapter = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [chapterId], null, FinancialScope.TarheElahi);
        await Store.CreateAsync(chapter, default);
        chapter = await Store.SetQuoteAsync(chapter.Id, _buyer.Id.Value,
            [new(chapterId, "فصل", 100, 0, 0, 100, ProductItemType.CourseChapter, "parent")],
            chapter.ReservationId, default);

        (await Store.PayAsync(chapter.Id, _buyer.Id.Value, chapter.ReservationId, default)).IsSuccess.Should().BeFalse();
        (await Financials()).Should().Be(before);
    }

    [CartPostgresFact]
    public async Task OwningChapterAllowsWholeCourseCheckoutAndPayment()
    {
        var chapterId = Guid.NewGuid().ToString();
        var parentId = "chaptered-course-" + Guid.NewGuid().ToString("N")[..8];

        var chapterCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [chapterId], null, FinancialScope.TarheElahi);
        await Store.CreateAsync(chapterCart, default);
        chapterCart = await Store.SetQuoteAsync(chapterCart.Id, _buyer.Id.Value,
            [new(chapterId, "فصل ۱", 100, 0, 0, 100, ProductItemType.CourseChapter, parentId)],
            chapterCart.ReservationId, default);
        (await Store.PayAsync(chapterCart.Id, _buyer.Id.Value, chapterCart.ReservationId, default)).IsSuccess.Should().BeTrue();

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Returns<CartQuoteRequest, CancellationToken>((req, _) => Task.FromResult(Result<CartQuote>.Success(
                new CartQuote(req.CartId, req.BuyerExternalUserId, req.CouponCode,
                    [new(parentId, "دوره فصلی", 100, 0, 0, 100, ProductItemType.Course)],
                    OriginalTotalInNoor: 100, PriceInNoor: 100))));

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        // 1. Repurchasing the same chapter is still rejected
        var duplicateChapter = await service.PrepareAsync(_buyer.Id.Value, Guid.NewGuid(),
            [new CartItemInput(chapterId, ProductItemType.CourseChapter, 1)], null, default);
        duplicateChapter.IsSuccess.Should().BeFalse();
        duplicateChapter.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        // 2. Purchasing the whole parent course after owning only one chapter succeeds at remaining price
        var wholeCourseCartId = Guid.NewGuid();
        var prepared = await service.PrepareAsync(_buyer.Id.Value, wholeCourseCartId, [parentId], null, default);
        prepared.IsSuccess.Should().BeTrue();
        prepared.Value.Status.Should().Be(nameof(CartStatus.Ready));
        prepared.Value.PriceInNoor.Should().Be(100m);

        var paid = await service.PurchaseAsync(_buyer.Id.Value, wholeCourseCartId, default);
        paid.IsSuccess.Should().BeTrue();
        paid.Value.Status.Should().Be(nameof(CartStatus.Paid));
        (await Financials()).Should().Be((800m, 2, 200m, 0m));

        // 3. After owning the whole course, buying the whole course again or another chapter is rejected
        var duplicateCourse = await service.PrepareAsync(_buyer.Id.Value, Guid.NewGuid(), [parentId], null, default);
        duplicateCourse.IsSuccess.Should().BeFalse();
        duplicateCourse.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        var otherChapterId = Guid.NewGuid().ToString();
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Returns<CartQuoteRequest, CancellationToken>((req, _) => Task.FromResult(Result<CartQuote>.Success(
                new CartQuote(req.CartId, req.BuyerExternalUserId, req.CouponCode,
                    [new(otherChapterId, "فصل ۲", 100, 0, 0, 100, ProductItemType.CourseChapter, parentId)],
                    OriginalTotalInNoor: 100, PriceInNoor: 100))));
        var otherChapter = await service.PrepareAsync(_buyer.Id.Value, Guid.NewGuid(),
            [new CartItemInput(otherChapterId, ProductItemType.CourseChapter, 1)], null, default);
        otherChapter.IsSuccess.Should().BeFalse();
        otherChapter.ErrorCode.Should().Be(CartErrorCodes.Conflict);
    }

    [CartPostgresFact]
    public async Task StrapiRejectionOfWholeChapteredCoursePreventsPayment()
    {
        var cart = await Ready(["chaptered-parent"]);
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        (await service.PurchaseAsync(_buyer.Id.Value, cart.Id, default)).IsSuccess.Should().BeFalse();
        (await Financials()).Should().Be((1000m, 0, 0m, 0m));
    }

    [CartPostgresFact]
    public async Task OutOfStockPrepareFailsCartReleasesOnceAndReturnsLineError()
    {
        var lineError = new CartLineError("product-1", CartStockReasons.InsufficientStock, 1);
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(CartStockFailure<CartQuote>.Create(lineError));
        var cartId = Guid.NewGuid();
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        var result = await service.PrepareAsync(_buyer.Id.Value, cartId,
            [new CartItemInput("product-1", ProductItemType.Product, 3)], null, default);

        result.ErrorCode.Should().Be(CartErrorCodes.StockUnavailable);
        ((ICartStockFailure)result).LineError.Should().Be(lineError);
        var cart = await Store.FindAsync(cartId, _buyer.Id.Value, default);
        cart!.Status.Should().Be(CartStatus.Failed);
        cart.Synchronized.Should().BeTrue();
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()), Times.Once);
        (await Financials()).Should().Be((1000m, 0, 0m, 0m));
    }

    [CartPostgresFact]
    public async Task OutOfStockCheckBeforePaymentFailsCartWithoutDebit()
    {
        var cart = await Ready();
        var lineError = new CartLineError("a", CartStockReasons.OutOfStock, 0);
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(CartStockFailure<bool>.Create(lineError));
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        var result = await service.PurchaseAsync(_buyer.Id.Value, cart.Id, default);

        result.ErrorCode.Should().Be(CartErrorCodes.StockUnavailable);
        ((ICartStockFailure)result).LineError.Should().Be(lineError);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Failed);
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()), Times.Once);
        (await Financials()).Should().Be((1000m, 0, 0m, 0m));
    }

    [CartPostgresFact]
    public async Task PurchaseReferenceRateIsFrozenAtPaymentAcrossReplayAndFreePurchase()
    {
        var paid = await Ready();
        using var scope = _provider.CreateScope();
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingRepository>();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        await settings.SetValueAsync("ConversionRate:RialToNoor", "137");
        (await service.PurchaseAsync(_buyer.Id.Value, paid.Id, default)).IsSuccess.Should().BeTrue();
        await settings.SetValueAsync("ConversionRate:RialToNoor", "991");
        (await service.PurchaseAsync(_buyer.Id.Value, paid.Id, default)).IsSuccess.Should().BeTrue();

        var free = await Ready(["free"], free: true);
        (await service.PurchaseAsync(_buyer.Id.Value, free.Id, default)).IsSuccess.Should().BeTrue();

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purchases = await db.Set<CoursePurchase>().AsNoTracking().ToListAsync();
        purchases.Where(x => x.CartId == paid.Id).Should().HaveCount(2)
            .And.OnlyContain(x => x.Snapshot.ReferenceRialPerNoorAtPurchaseTime == 137m);
        purchases.Single(x => x.CartId == free.Id).Snapshot.ReferenceRialPerNoorAtPurchaseTime.Should().Be(991m);
        (await Financials()).Should().Be((811m, 3, 189m, 0m));
    }

    [CartPostgresFact]
    public async Task MissingOrInvalidReferenceRateBlocksCartPayment()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingRepository>();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        var wallet = await db.Set<Wallet>().SingleAsync(x => x.UserId == _buyer.Id);
        // خرید با کسری موجودی و شارژ تأییدشده برای بررسی حفظ وضعیت AwaitingTopUp و بازیابی خرید
        var readyCart = await Ready(["missing"]);
        await db.Set<Domain.Modules.Settings.SystemSetting>().ExecuteDeleteAsync();

        var before = await Financials();
        var missingResult = await service.PurchaseAsync(_buyer.Id.Value, readyCart.Id, default);
        missingResult.IsFailure.Should().BeTrue();
        missingResult.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        missingResult.ErrorMessage.Should().Be(CartErrors.PurchaseUnavailable);

        foreach (var badValue in new[] { "invalid", "0", "-1", "1.5" })
        {
            await SetLegacySystemSettingAsync(db, "ConversionRate:RialToNoor", badValue, DateTime.UtcNow);
            var invalidResult = await service.PurchaseAsync(_buyer.Id.Value, readyCart.Id, default);
            invalidResult.IsFailure.Should().BeTrue();
            invalidResult.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
            invalidResult.ErrorMessage.Should().Be(CartErrors.PurchaseUnavailable);
        }

        // خطای نرخ نباید پیش از بررسی آن استرپی را صدا بزند یا وضعیت سبد را تغییر دهد
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Never);
        (await Store.FindAsync(readyCart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Ready);
        (await db.Set<CoursePurchase>().AsNoTracking().CountAsync()).Should().Be(0);
        (await Financials()).Should().Be(before);

        // محاسبه کسری با نرخ نامعتبر باید Result ساختاریافته برگرداند، نه Exception
        var shortCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["short"], null, FinancialScope.TarheElahi);
        await db.Set<Cart>().Where(x => x.Id == readyCart.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, CartStatus.Failed).SetProperty(x => x.Synchronized, true));
        (await Store.CreateAsync(shortCart, default)).IsSuccess.Should().BeTrue();
        shortCart = await Store.SetQuoteAsync(shortCart.Id, _buyer.Id.Value,
            [new("short", "دوره گران", wallet.WithdrawableBalance + 50, 0, 0, wallet.WithdrawableBalance + 50)],
            shortCart.ReservationId, default);
        var getShort = await service.GetAsync(_buyer.Id.Value, shortCart.Id, default);
        getShort.IsFailure.Should().BeTrue();
        getShort.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        var getActiveShort = await service.GetActiveAsync(_buyer.Id.Value, default);
        getActiveShort.IsFailure.Should().BeTrue();
        getActiveShort.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        (await Store.FindAsync(shortCart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Ready);

        // شبیه‌سازی شارژ تأییدشده روی سبد AwaitingTopUp با نرخ نامعتبر، سپس اصلاح نرخ و تکمیل بدون اثر مالی تکراری
        var topUp = TopUpRequest.CreateGateway(_buyer.Id, 50m, 137m, FinancialScope.TarheElahi);
        topUp.AttachToCart(shortCart.Id);
        topUp.ConfirmGateway("pg-rate-tx", "pg-rate-rrn", "SEP").IsSuccess.Should().BeTrue();
        await InsertLegacyTopUpRowAsync(db, topUp, DateTime.UtcNow);
        wallet.ApplyCredit(50m);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Carts\" SET \"Status\" = 'AwaitingTopUp', \"TopUpRequestId\" = {topUp.Id.Value} WHERE \"Id\" = {shortCart.Id}");

        var creditedBalance = (await Financials()).Balance;
        var blockedAfterTopUp = await service.PurchaseAsync(_buyer.Id.Value, shortCart.Id, default);
        blockedAfterTopUp.IsFailure.Should().BeTrue();
        blockedAfterTopUp.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        (await Store.FindAsync(shortCart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.AwaitingTopUp);
        (await TopUpIdsOfCartAsync(shortCart.Id)).Should().Equal(topUp.Id.Value);
        (await Financials()).Balance.Should().Be(creditedBalance);
        (await db.Set<CoursePurchase>().AsNoTracking().CountAsync()).Should().Be(0);
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Never);

        await settings.SetValueAsync("ConversionRate:RialToNoor", "137");
        var recovered = await service.PurchaseAsync(_buyer.Id.Value, shortCart.Id, default);
        recovered.IsSuccess.Should().BeTrue();
        recovered.Value.Status.Should().Be(nameof(CartStatus.Paid));
        var afterPaid = await Financials();
        afterPaid.Purchases.Should().Be(1);
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Once);

        // تکرار خرید موفق قبلی حتی با نرخ نامعتبر باید Idempotent بماند
        await SetLegacySystemSettingAsync(db, "ConversionRate:RialToNoor", "invalid", DateTime.UtcNow);
        var replay = await service.PurchaseAsync(_buyer.Id.Value, shortCart.Id, default);
        replay.IsSuccess.Should().BeTrue();
        replay.Value.Status.Should().Be(nameof(CartStatus.Paid));
        (await Financials()).Should().Be(afterPaid);
    }
    [CartPostgresFact]
    public async Task ReferenceRateMigrationLeavesExistingPurchasesNull()
    {
        var cart = await Ready();
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261018095758_MoveCourseCartDiscountsToCart");
        await SetLegacySystemSettingAsync(db, "ConversionRate:RialToNoor", "991", DateTime.UtcNow);
        // رویهٔ مصوب ۲۰۲۶-۱۰-۳۱: دادهٔ سبد پیش از عبور از مهاجرت ادغام پاک می‌شود؛ خرید، شارژ و Ledger حفظ‌اند.
        await db.Database.ExecuteSqlRawAsync("DELETE FROM \"CourseCarts\"");
        await migrator.MigrateAsync();

        var purchases = await db.Set<CoursePurchase>().AsNoTracking().ToListAsync();
        purchases.Should().HaveCount(2).And.OnlyContain(x => x.Snapshot.ReferenceRialPerNoorAtPurchaseTime == null);
        (await Financials()).Should().Be((811m, 2, 189m, 0m));
    }

    [CartPostgresFact]
    public async Task MigrationClearsTestCartsButPreservesPurchasesWalletAndLedger()
    {
        var cart = await Ready();
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync("20261018061504_AddCourseCartPaymentRetries");
        var json = await db.Database.SqlQuery<string>($"SELECT \"Items\"::text AS \"Value\" FROM \"CourseCarts\" WHERE \"Id\" = {cart.Id}").SingleAsync();
        var items = System.Text.Json.JsonSerializer.Deserialize<LegacyCartJsonItem[]>(json);
        items!.Select(x => (x.ExternalCourseId, x.Title, x.BasePriceInNoor, x.PriceInNoor))
            .Should().Equal(cart.Items.Select(x => (x.ExternalItemId, x.Title, x.PriceInNoor, x.AllocatedAmountInNoor)));
        await migrator.MigrateAsync();
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default)).Should().BeNull();
        (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM \"CartItems\"").SingleAsync()).Should().Be(0);
        (await Financials()).Should().Be((811m, 2, 189m, 0m));
    }

    [CartPostgresFact]
    public async Task MigrationChainWithWipedCartsPreservesFinancialsAndMergedAllocation()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["a", "b"], "OFF", FinancialScope.TarheElahi);
        await Store.CreateAsync(cart, default);
        cart = await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value,
            [new("a", "الف", 200, 10, 20, 170), new("b", "ب", 100, 100, 0, 0)], cart.ReservationId, default);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator = db.GetService<IMigrator>();

        // بازگشت تا پیش از مهاجرت ادغام: مسیر Down باید مبلغ تخصیصی را به جدول تخصیص برگرداند.
        await migrator.MigrateAsync("20261018095758_MoveCourseCartDiscountsToCart");
        var restoredAllocations = await db.Database.SqlQuery<int>(
            $"SELECT count(*)::int AS \"Value\" FROM \"CourseCartPurchaseAllocations\"").SingleAsync();
        var restoredAllocationSum = await db.Database.SqlQuery<decimal>(
            $"SELECT COALESCE(SUM(\"AmountInNoor\"), 0) AS \"Value\" FROM \"CourseCartPurchaseAllocations\"").SingleAsync();
        restoredAllocations.Should().Be(2);
        restoredAllocationSum.Should().Be(170m);

        // رویهٔ مصوب ۲۰۲۶-۱۰-۳۱: دادهٔ سبد پیش از عبور از مهاجرت ادغام پاک می‌شود؛ خرید و Ledger حفظ‌اند.
        await migrator.MigrateAsync("20261018074939_NormalizeCourseCartItems");
        await db.Database.ExecuteSqlRawAsync("DELETE FROM \"CourseCarts\"");
        await migrator.MigrateAsync();
        (await Financials()).Should().Be((1000m, 0, 0m, 0m));

        var fresh = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["a", "b"], "OFF", FinancialScope.TarheElahi);
        (await Store.CreateAsync(fresh, default)).IsSuccess.Should().BeTrue();
        fresh = await Store.SetQuoteAsync(fresh.Id, _buyer.Id.Value,
            [new("a", "الف", 200, 10, 20, 170), new("b", "ب", 100, 100, 0, 0)], fresh.ReservationId, default);
        fresh.Items.Select(x => x.AllocatedAmountInNoor).Should().Equal(170m, 0m);
        fresh.ItemDiscountInNoor.Should().Be(110);
        fresh.CouponDiscountInNoor.Should().Be(20);
        fresh.Total.Should().Be(170);
        (await Store.PayAsync(fresh.Id, _buyer.Id.Value, fresh.ReservationId, default)).IsSuccess.Should().BeTrue();
        (await Financials()).Should().Be((830m, 2, 170m, 0m));
    }

    [CartPostgresFact]
    public async Task ExternalItemIdRenameMigrationKeepsCartRowsAcrossDownAndUp()
    {
        const string previousMigration = "20261107081202_AddOrderSettlementPeriods";
        var cart = await Ready(["a", "b"]);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(previousMigration);
        var legacyIds = await db.Database.SqlQuery<string>(
                $"SELECT \"ExternalCourseId\" AS \"Value\" FROM \"CartItems\" WHERE \"CartId\" = {cart.Id} ORDER BY 1")
            .ToListAsync();
        legacyIds.Should().Equal("a", "b");

        await migrator.MigrateAsync();
        var restored = await Store.FindAsync(cart.Id, _buyer.Id.Value, default);
        restored!.Items.Select(x => (x.ExternalItemId, x.Title, x.PriceInNoor, x.AllocatedAmountInNoor))
            .Should().Equal(cart.Items.Select(x => (x.ExternalItemId, x.Title, x.PriceInNoor, x.AllocatedAmountInNoor)));
        // عبور دوباره از مهاجرت، نسخهٔ snapshot را به صفر برمی‌گرداند؛ پرداخت بدون quote تازه ممنوع است.
        var stalePay = await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default);
        stalePay.IsSuccess.Should().BeFalse();
        stalePay.ErrorCode.Should().Be(CartErrorCodes.StaleQuote);
    }

    /// <summary>قالب JSON سبد پیش از نرمال‌سازی؛ نام کلید همان ستون قدیمی است.</summary>
    private sealed record LegacyCartJsonItem(string ExternalCourseId, string Title, decimal BasePriceInNoor, decimal PriceInNoor);

    [CartPostgresFact]
    public async Task RelationalItemsPreserveSnapshotOrderAcrossReplayAndRecovery()
    {
        var cart = await Ready(["z", "A", "a"]);
        var loaded = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        loaded.Items.Should().Equal(cart.Items);
        loaded.Items.Select(x => x.ExternalItemId).Should().Equal("A", "a", "z");
        (await Store.CreateAsync(Cart.Create(cart.Id, _buyer.Id.Value, _buyer.ExternalUserId, cart.RequestedItemSignatures, "OFF", FinancialScope.TarheElahi), default)).Value.Items.Should().Equal(cart.Items);
        await Store.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, default);
        (await Store.GetPendingAsync(default)).Single(x => x.Id == cart.Id).Items.Should().Equal(cart.Items);
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM \"CartItems\" WHERE \"CartId\" = {cart.Id}").SingleAsync()).Should().Be(3);
    }

    [CartPostgresFact]
    public async Task ReopeningRemovesOldRowsAndReplacesQuoteWithoutDuplicates()
    {
        var cart = await Ready();
        await Store.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, default);
        await Store.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, cart.ReservationId, default);
        var reopened = (await Store.ReopenAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).Value;
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Items.Should().BeEmpty();
        CartQuoteItem[] quote = [new("a", "قیمت تازه", 200, 10, 20, 170), new("b", "رایگان", 100, 100, 0, 0)];
        await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, quote, reopened.ReservationId, default);
        var loaded = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        loaded.Items.Should().Equal(quote.Select(x => new CartItem(
            x.ExternalItemId, x.Title, x.BasePriceInNoor, x.PriceInNoor,
            x.Type, x.ParentExternalId, x.Quantity, x.ItemDiscountInNoor, x.CouponDiscountInNoor)));
        loaded.ItemDiscountInNoor.Should().Be(110);
        loaded.CouponDiscountInNoor.Should().Be(20);
        loaded.Items.Sum(x => x.AllocatedAmountInNoor).Should().Be(170);
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, reopened.ReservationId, default)).IsSuccess.Should().BeTrue();
        (await Financials()).Should().Be((830m, 2, 170m, 0m));
    }

    [CartPostgresFact]
    public async Task ShippingAddressIsPersistedWithProductQuoteAndReplacedOnReopen()
    {
        var first = new ShippingAddress("v1", "ProvinceA", "CityA", null, "StreetA 1", "RecipientA", "09120000001", "city-a");
        var second = new ShippingAddress("v2", "ProvinceB", "CityB", "1234567890", "StreetB 2", "RecipientB", "09120000002");
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("book", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        (await Store.CreateAsync(cart, default)).IsSuccess.Should().BeTrue();
        CartQuoteItem[] quote = [new("book", "Book", 50, 0, 0, 50, ProductItemType.Product, null, 1)];

        await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, quote, 0m, null, first, cart.ReservationId, default);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.ShippingAddress.Should().Be(first);

        await Store.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, default);
        await Store.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, cart.ReservationId, default);
        var reopened = (await Store.ReopenAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).Value;
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.ShippingAddress.Should().BeNull();

        await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, quote, 0m, null, second, reopened.ReservationId, default);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.ShippingAddress.Should().Be(second);
    }

    [CartPostgresFact]
    public async Task RequestPostexPackagingIsPersistedAndReplacedOnReopen()
    {
        var address = new ShippingAddress("v1", "ProvinceA", "CityA", null, "StreetA 1", "RecipientA", "09120000001", "city-a");
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("book", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        (await Store.CreateAsync(cart, default)).IsSuccess.Should().BeTrue();
        CartQuoteItem[] quote = [new("book", "Book", 50, 0, 0, 50, ProductItemType.Product, null, 1)];

        await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, quote, 10m, "برآورد پستکس", address, "ramsar", "رامسر", null, 0m, 500_000m, true, cart.ReservationId, default);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.RequestPostexPackaging.Should().BeTrue();

        await Store.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, default);
        await Store.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, cart.ReservationId, default);
        var reopened = (await Store.ReopenAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).Value;
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.RequestPostexPackaging.Should().BeFalse();

        await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, quote, 15m, "ارسال ثابت داخلی", address, "ramsar", "رامسر", null, 5m, null, false, reopened.ReservationId, default);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.RequestPostexPackaging.Should().BeFalse();
    }

    [CartPostgresFact]
    public async Task CourseOnlyQuoteStoresNoShippingAddress()
    {
        var address = new ShippingAddress("v1", "ProvinceA", "CityA", null, "StreetA 1", "RecipientA", "09120000001");
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["course"], null, FinancialScope.TarheElahi);
        (await Store.CreateAsync(cart, default)).IsSuccess.Should().BeTrue();

        await Store.SetQuoteAsync(cart.Id, _buyer.Id.Value, [new("course", "Course", 10, 0, 0, 10)], 0m, null, address,
            cart.ReservationId, default);

        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.ShippingAddress.Should().BeNull();
    }

    [CartPostgresFact]
    public async Task DatabaseRejectsInvalidAmountsDuplicateCoursesAndMissingCart()
    {
        var cart = await Ready();
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        Func<Task> negative = () => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"CartItems\" SET \"PriceInNoor\" = -1 WHERE \"CartId\" = {cart.Id}");
        Func<Task> inconsistent = () => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"Carts\" SET \"ItemDiscountInNoor\" = -1 WHERE \"Id\" = {cart.Id}");
        Func<Task> fractional = () => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"CartItems\" SET \"PriceInNoor\" = 94.5 WHERE \"CartId\" = {cart.Id}");
        Func<Task> duplicate = () => db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO \"CartItems\" SELECT * FROM \"CartItems\" WHERE \"CartId\" = {cart.Id}");
        Func<Task> orphan = () => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE \"CartItems\" SET \"CartId\" = {Guid.NewGuid()} WHERE \"CartId\" = {cart.Id}");
        foreach (var invalid in new[] { negative, inconsistent, fractional })
            (await invalid.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
        (await duplicate.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        (await orphan.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.ForeignKeyViolation);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Items.Should().Equal(cart.Items);
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM \"Carts\" WHERE \"Id\" = {cart.Id}");
        (await db.Database.SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM \"CartItems\" WHERE \"CartId\" = {cart.Id}").SingleAsync()).Should().Be(0);
        (await Financials()).Should().Be((1000m, 0, 0m, 0m));
    }
    [CartPostgresFact]
    public async Task CancelReadyCartReleasesReservationAndCannotDebit()
    {
        var cart = await Ready();
        using var scope = _provider.CreateScope();
        var result = await scope.ServiceProvider.GetRequiredService<CartService>().CancelAsync(_buyer.Id.Value, cart.Id, default);
        result.Value.Status.Should().Be("Failed");
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Synchronized.Should().BeTrue();
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsFailure.Should().BeTrue();
        (await Financials()).Should().Be((1000m, 0, 0m, 0m));
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()), Times.Once);
    }
    [CartPostgresFact]
    public async Task CancelCannotChangeAnotherBuyersCart()
    {
        var cart = await Ready();
        (await Store.CancelAsync(cart.Id, Guid.NewGuid(), default)).ErrorCode.Should().Be(CartErrorCodes.NotFound);
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Ready);
    }
    [CartPostgresFact]
    public async Task CancelCannotReleaseAwaitingBankResultOrPaidCart()
    {
        var cart = await AwaitingTopUp();
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        (await service.CancelAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("AwaitingTopUp");
        await ConfirmTopUp(cart);
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();
        (await service.CancelAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("Paid");
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()), Times.Never);
        (await Financials()).Should().Be((.2m, 2, 189m, 0m));
    }
    [CartPostgresFact]
    public async Task CancellationRacingPaymentCannotReleasePaidCartOrDebitFailedCart()
    {
        var cart = await Ready();
        await Task.WhenAll(Store.CancelAsync(cart.Id, _buyer.Id.Value, default), Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default));
        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        if (current.Status == CartStatus.Paid)
            (await Financials()).Should().Be((811m, 2, 189m, 0m));
        else
        {
            current.Status.Should().Be(CartStatus.Failed);
            (await Financials()).Should().Be((1000m, 0, 0m, 0m));
        }
    }
    [CartPostgresFact]
    public async Task ParallelReplayDebitsWholeCartOnceAndPreservesLedgerSum()
    {
        var cart = await Ready();
        var results = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)));
        results.Should().OnlyContain(x => x.IsSuccess);
        var values = await Financials();
        values.Should().Be((811m, 2, 189m, 0m));
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Set<CoursePurchase>().ToListAsync()).Should().OnlyContain(x => x.CartId == cart.Id && x.Status == CoursePurchaseStatus.Debited);
    }
    [CartPostgresFact]
    public async Task OverlappingConcurrentCartsCannotPurchaseSameCourseTwice()
    {
        var first = await Ready(["a", "b"]);
        var blocked = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["a", "c"], "OFF", FinancialScope.TarheElahi);
        var blockedCreate = await Store.CreateAsync(blocked, default);
        blockedCreate.IsFailure.Should().BeTrue();
        blockedCreate.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        (await Store.PayAsync(first.Id, _buyer.Id.Value, first.ReservationId, default)).IsSuccess.Should().BeTrue();

        var second = await Ready(["a", "c"]);
        (await Store.PayAsync(second.Id, _buyer.Id.Value, second.ReservationId, default)).IsSuccess.Should().BeFalse();
        (await Financials()).Should().Be((811m, 2, 189m, 0m));
    }
    [CartPostgresFact]
    public async Task FreeCartHasPurchasesAndNoLedgerOrDebit()
    {
        var cart = await Ready(free: true);
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();
        (await Financials()).Should().Be((1000m, 2, 0m, 0m));
    }
    [CartPostgresFact]
    public async Task AnotherBuyerCannotReadCartOrReuseItsId()
    {
        var cart = await Ready();
        (await Store.FindAsync(cart.Id, Guid.NewGuid(), default)).Should().BeNull();
        (await Store.CreateAsync(Cart.Create(cart.Id, Guid.NewGuid(), "other", ["a", "b"], "OFF", FinancialScope.TarheElahi), default)).IsFailure.Should().BeTrue();
    }
    [CartPostgresFact]
    public async Task StrapiOutageAfterDebitIsRecoveredWithoutSecondDebit()
    {
        var cart = await Ready();
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "commit", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable));
        using (var scope = _provider.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CartService>();
            var response = await service.PurchaseAsync(_buyer.Id.Value, cart.Id, default);
            response.Value.Status.Should().Be("Paid");
            response.Value.Items.Should().OnlyContain(x => x.PurchaseStatus == "DeliveryPending");
            var pending = await Store.FindAsync(cart.Id, _buyer.Id.Value, default);
            pending!.SyncAttempts.Should().Be(1);
            pending.LastSyncErrorCode.Should().Be(CartErrorCodes.Unavailable);
        }
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "commit", It.IsAny<CancellationToken>())).ReturnsAsync(Result.Success());
        using (var scope = _provider.CreateScope())
        {
            var service = scope.ServiceProvider.GetRequiredService<CartService>();
            await service.ProcessAsync((await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!, default);
            (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value.Items.Should().OnlyContain(x => x.PurchaseStatus == "Completed");
        }
        (await Financials()).Should().Be((811m, 2, 189m, 0m));
    }
    [CartPostgresFact]
    public async Task InsufficientBalanceDoesNotPartiallyPurchaseOrDebit()
    {
        var cart = await Ready();
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<Wallet>().SingleAsync(x => x.UserId == _buyer.Id)).ApplyDebit(900);
            await db.SaveChangesAsync();
        }
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).ErrorCode.Should().Be(CartErrorCodes.InsufficientBalance);
        (await Financials()).Should().Be((100m, 0, 0m, 0m));
    }
    private async Task<Cart> AwaitingTopUp()
    {
        var cart = await Ready();
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<Wallet>().SingleAsync(x => x.UserId == _buyer.Id)).ApplyDebit(979.8m);
            await db.SaveChangesAsync();
            await scope.ServiceProvider.GetRequiredService<ISystemSettingRepository>().SetValueAsync("ConversionRate:RialToNoor", "137");
        }
        var results = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default)));
        results.Should().OnlyContain(x => x.IsSuccess);
        results.Select(x => x.Value.TopUpRequestId).Distinct().Should().ContainSingle();
        results[0].Value.AmountRial.Should().Be(169 * 137);
        return (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
    }
    private async Task ConfirmTopUp(Cart cart)
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(cart.TopUpRequestId!.Value));
        topUp!.AmountNoor.Should().Be(169);
        topUp.PendingItems.Should().BeEmpty();
        topUp.ConfirmGateway("cart-test-bank", "reference", "SEP").IsSuccess.Should().BeTrue();
        await scope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(topUp);
    }
    [CartPostgresFact]
    public async Task ConfirmedTopUpIsPurchasedByRecoveryWithoutBrowserAndPreservesFrozenPrice()
    {
        var cart = await AwaitingTopUp();
        using (var rateScope = _provider.CreateScope())
        {
            await rateScope.ServiceProvider.GetRequiredService<ISystemSettingRepository>()
                .SetValueAsync("ConversionRate:RialToNoor", "991");
        }
        await ConfirmTopUp(cart);
        (await Store.GetPendingAsync(default)).Should().Contain(x => x.Id == cart.Id);
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        await service.ProcessAsync(cart, default); await service.ProcessAsync(cart, default);
        var result = await service.GetAsync(_buyer.Id.Value, cart.Id, default);
        result.Value.Status.Should().Be("Paid"); result.Value.Items.Should().OnlyContain(x => x.PurchaseStatus == "Completed");
        result.Value.PriceInNoor.Should().Be(189); result.Value.TopUpStatus.Should().Be("Confirmed");
        (await Financials()).Should().Be((.2m, 2, 189m, 0m));
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var purchases = await db.Set<CoursePurchase>().AsNoTracking().ToListAsync();
        purchases.Should().OnlyContain(x => x.Snapshot.ReferenceRialPerNoorAtPurchaseTime == 991m);
        var topUp = await db.Set<TopUpRequest>().AsNoTracking().SingleAsync();
        topUp.RialPerNoorSnapshot.Should().Be(137m);
        _pricing.Verify(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        (await Store.FindByTopUpAsync(cart.TopUpRequestId!.Value, _buyer.Id.Value, default))!.Id.Should().Be(cart.Id);
        (await Store.FindByTopUpAsync(cart.TopUpRequestId.Value, Guid.NewGuid(), default)).Should().BeNull();
    }
    [CartPostgresFact]
    public async Task FailedPurchaseAfterConfirmedTopUpKeepsCreditedNoorAndReleasesCoupon()
    {
        var cart = await AwaitingTopUp(); await ConfirmTopUp(cart);
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        await service.ProcessAsync(cart, default);
        (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("Failed");
        (await Financials()).Should().Be((189.2m, 0, 0m, 0m));
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()), Times.Once);
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "commit", It.IsAny<CancellationToken>()), Times.Never);
    }

    [CartPostgresFact]
    public async Task RejectedPaymentRetriesSameCartWithFreshQuoteAndRetainsEveryAttempt()
    {
        var cart = await AwaitingTopUp();
        var previousTopUp = cart.TopUpRequestId!.Value;
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
            topUp!.CancelGateway("SEP", "لغو قطعی آزمون");
            await db.SaveChangesAsync();
        }
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));
        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        var previews = await Task.WhenAll(Enumerable.Range(0, 3).Select(async _ =>
        {
            using var requestScope = _provider.CreateScope();
            return await requestScope.ServiceProvider.GetRequiredService<CartService>()
                .PrepareAsync(_buyer.Id.Value, cart.Id, [new("a", ProductItemType.Course, 1), new("b", ProductItemType.Course, 1)], "OFF", null, default, expectedReservationId: cart.ReservationId);
        }));
        // طبق قرارداد H02: در سه درخواست هم‌زمان با همان نسخهٔ رزرو قبلی، دقیقاً درخواست برنده بازگشایی و قیمت تازه را می‌گیرد
        // و درخواست‌های دیررس با نسخهٔ رزرو قدیمی نباید رزرو تازه را آزاد کنند (CART_CONFLICT).
        previews.Where(x => x.IsSuccess)
            .Should().ContainSingle(x => x.Value.CartId == cart.Id && x.Value.PriceInNoor == 270);
        previews.Where(x => x.IsFailure)
            .Should().OnlyContain(x => x.ErrorCode == CartErrorCodes.Conflict);
        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        current.ReservationId.Should().NotBe(cart.ReservationId);
        (await Store.FindByTopUpAsync(previousTopUp, _buyer.Id.Value, default))!.Id.Should().Be(cart.Id);
        // پاسخ و کار بازیابی نسل قبلی نباید سبد تازه را ببندند یا رزرو تازه را آزادشده اعلام کنند.
        await Store.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, default);
        await Store.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, cart.ReservationId, default);
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsFailure.Should().BeTrue();
        current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        current.Status.Should().Be(CartStatus.Ready); current.Synchronized.Should().BeFalse();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default)));
        attempts.Should().OnlyContain(x => x.IsSuccess);
        attempts.Select(x => x.Value.TopUpRequestId).Distinct().Should().ContainSingle();
        attempts[0].Value.TopUpRequestId.Should().NotBe(previousTopUp);
        attempts[0].Value.AmountRial.Should().Be(250 * 137);
        using var verifyScope = _provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.Set<Cart>().CountAsync()).Should().Be(1);
        (await verifyDb.Set<TopUpRequest>().CountAsync()).Should().Be(2);
        (await Financials()).Should().Be((20.2m, 0, 0m, 0m));
        var retryTopUp = await verifyDb.Set<TopUpRequest>().FindAsync(new TopUpRequestId(attempts[0].Value.TopUpRequestId));
        retryTopUp!.ConfirmGateway("retry-bank", "retry-reference", "SEP").IsSuccess.Should().BeTrue();
        await verifyScope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(retryTopUp);
        current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        await service.ProcessAsync(current, default);
        await service.ProcessAsync(cart, default);
        (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("Paid");
        (await Financials()).Should().Be((.2m, 2, 270m, 0m));
        _pricing.Verify(x => x.TransitionAsync(It.Is<CartTransitionRequest>(r => r.CartId == current.ReservationId),
            "release", It.IsAny<CancellationToken>()), Times.Never);
    }

    [CartPostgresFact]
    public async Task PendingPaymentAllowsRepaymentWithFreshQuoteAndRetainsOldTopUp()
    {
        var cart = await AwaitingTopUp();
        var previousTopUp = cart.TopUpRequestId!.Value;

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));

        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        var preview = await service.PrepareAsync(
            _buyer.Id.Value, cart.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: cart.ReservationId);
        preview.IsSuccess.Should().BeTrue();
        preview.Value.CartId.Should().Be(cart.Id);
        preview.Value.PriceInNoor.Should().Be(270);

        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        current.ReservationId.Should().NotBe(cart.ReservationId);
        current.TopUpRequestId.Should().BeNull();
        (await TopUpIdsOfCartAsync(cart.Id)).Should().Contain(previousTopUp);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default)));
        attempts.Should().OnlyContain(x => x.IsSuccess);
        var retryTopUpId = attempts[0].Value.TopUpRequestId;
        retryTopUpId.Should().NotBe(previousTopUp);

        using var verifyScope = _provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.Set<TopUpRequest>().CountAsync()).Should().Be(2);
        var oldTopUp = await verifyDb.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
        oldTopUp!.Status.Should().Be(TopUpStatus.Pending);
    }

    [CartPostgresFact]
    public async Task AmbiguousGatewayResultMovesTopUpToUnderReviewAndAllowsCartRepayment()
    {
        var cart = await AwaitingTopUp();
        var previousTopUp = cart.TopUpRequestId!.Value;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
            var result = topUp!.RecordGatewayResult(
                "evt-ambig-1",
                "SEP",
                GatewayResultKinds.Unknown,
                "ambig-ref",
                "ambig-rrn",
                "-2",
                10000,
                10000,
                DateTime.UtcNow);
            result.IsSuccess.Should().BeTrue();
            topUp.Status.Should().Be(TopUpStatus.UnderReview);
            topUp.IsUnderReview.Should().BeTrue();

            topUp.OpenFinancialReview("case-ambig-1", FinancialReviewReasonCodes.VerifyUnknown);
            topUp.ReviewCaseId.Should().Be("case-ambig-1");
            topUp.Status.Should().Be(TopUpStatus.UnderReview);

            await db.SaveChangesAsync();
        }

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));

        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        var preview = await service.PrepareAsync(
            _buyer.Id.Value, cart.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: cart.ReservationId);
        preview.IsSuccess.Should().BeTrue();
        preview.Value.PriceInNoor.Should().Be(270);

        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        current.ReservationId.Should().NotBe(cart.ReservationId);
        current.TopUpRequestId.Should().BeNull();
        (await TopUpIdsOfCartAsync(cart.Id)).Should().Contain(previousTopUp);

        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default)));
        attempts.Should().OnlyContain(x => x.IsSuccess);
        var retryTopUpId = attempts[0].Value.TopUpRequestId;
        retryTopUpId.Should().NotBe(previousTopUp);

        var order = await service.GetAsync(_buyer.Id.Value, cart.Id, default);
        order.Value.Status.Should().Be("AwaitingTopUp");
        order.Value.TopUpRequestId.Should().Be(retryTopUpId);
        order.Value.IsUnderReview.Should().BeFalse();

        var cartInDb = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        (await TopUpIdsOfCartAsync(cart.Id)).Should().Contain(previousTopUp);
    }

    [CartPostgresFact]
    public async Task LateConfirmationOfOldTopUpUnderReviewOnlyCreditsNoorWithoutDuplicatePurchase()
    {
        var cart = await AwaitingTopUp();
        var previousTopUpId = cart.TopUpRequestId!.Value;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUpId));
            topUp!.RecordGatewayResult(
                "evt-ambig-2",
                "SEP",
                GatewayResultKinds.Unknown,
                "ambig-ref-2",
                "ambig-rrn-2",
                "-2",
                10000,
                10000,
                DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));

        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        await service.PrepareAsync(_buyer.Id.Value, cart.Id, ["a", "b"], "OFF", default);

        var retryAttempt = await Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default);
        var retryTopUpId = retryAttempt.Value.TopUpRequestId;

        using (var settleScope = _provider.CreateScope())
        {
            var db = settleScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var retryTopUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(retryTopUpId));
            retryTopUp!.ConfirmGateway("retry-bank-ref", "retry-rrn", "SEP").IsSuccess.Should().BeTrue();
            await settleScope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(retryTopUp);
        }

        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        await service.ProcessAsync(current, default);
        (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("Paid");

        var financialsAfterPurchase = await Financials();
        financialsAfterPurchase.Purchases.Should().Be(2);

        // تأیید دیرهنگام شارژ قبلی در حال بررسی
        using (var lateScope = _provider.CreateScope())
        {
            var db = lateScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var oldTopUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUpId));
            oldTopUp!.ConfirmGateway("late-bank-ref", "late-rrn", "SEP").IsSuccess.Should().BeTrue();
            await lateScope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(oldTopUp);
        }

        // پردازش مجدد سبد توسط ریکاوری پس‌زمینه
        await service.ProcessAsync(current, default);

        var financialsAfterLateConfirm = await Financials();
        financialsAfterLateConfirm.Purchases.Should().Be(2);
        financialsAfterLateConfirm.Debit.Should().Be(financialsAfterPurchase.Debit);
        financialsAfterLateConfirm.Balance.Should().Be(financialsAfterPurchase.Balance + 169m);
    }

    [CartPostgresFact]
    public async Task ManualRefundProtectionRejectsSubsequentGatewayConfirmation()
    {
        var cart = await AwaitingTopUp();
        var topUpId = cart.TopUpRequestId!.Value;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(topUpId));
            topUp!.RecordGatewayResult("evt-rev-fail", "SEP", GatewayResultKinds.ReverseFailed, "ref-1", "rrn-1", null, 10000, 10000, DateTime.UtcNow);
            topUp.Status.Should().Be(TopUpStatus.UnderReview);

            topUp.OpenFinancialReview("case-refund-prot", FinancialReviewReasonCodes.ReverseUnknown);
            topUp.ResolveManualReview("case-refund-prot", FinancialReviewOutcomeCodes.ManualRefund, null,
                new(Guid.NewGuid(), 1, new DateOnly(2026, 10, 27), null, null, null, null, null, "bank-refund-slip-999"),
                Guid.NewGuid(), "مدیر مالی").IsSuccess.Should().BeTrue();

            topUp.Status.Should().Be(TopUpStatus.ManuallyRefunded);
            topUp.ManualRefundReference.Should().Be("bank-refund-slip-999");
            await db.SaveChangesAsync();
        }

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(topUpId));
            var recordLate = topUp!.RecordGatewayResult("evt-late-after-refund", "SEP", GatewayResultKinds.Verified, "late-ref", "late-rrn", "0", 10000, 10000, DateTime.UtcNow);
            recordLate.IsFailure.Should().BeTrue();

            var confirmResult = topUp.ConfirmGateway("late-ref", "late-rrn", "SEP");
            confirmResult.IsFailure.Should().BeTrue();

            topUp.Status.Should().Be(TopUpStatus.ManuallyRefunded);
        }
    }

    [CartPostgresFact]
    public async Task ConcurrentCreateTopUpAttemptsProduceSingleActiveTopUpAndPreserveHistory()
    {
        var cart = await AwaitingTopUp();
        var firstTopUpId = cart.TopUpRequestId!.Value;

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(firstTopUpId));
            topUp!.RecordGatewayResult("evt-unknown", "SEP", GatewayResultKinds.Unknown, "ref-u", "rrn-u", "-2", 10000, 10000, DateTime.UtcNow);
            await db.SaveChangesAsync();
        }

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));

        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        await service.PrepareAsync(_buyer.Id.Value, cart.Id, ["a", "b"], "OFF", default);

        var tasks = Enumerable.Range(0, 5).Select(_ => Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default)).ToArray();
        var results = await Task.WhenAll(tasks);

        results.Should().OnlyContain(r => r.IsSuccess);
        var activeTopUpIds = results.Select(r => r.Value.TopUpRequestId).Distinct().ToList();
        activeTopUpIds.Should().ContainSingle();
        var newTopUpId = activeTopUpIds[0];
        newTopUpId.Should().NotBe(firstTopUpId);

        using var verifyScope = _provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await verifyDb.Set<TopUpRequest>().CountAsync()).Should().Be(2);

        var finalCart = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        finalCart.TopUpRequestId.Should().Be(newTopUpId);
        (await TopUpIdsOfCartAsync(cart.Id)).Should().Contain(firstTopUpId);
    }

    [CartPostgresFact]
    public async Task BuyerCourseUniqueConstraintExistsInEfModelAndPostgresDatabase()
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // ۱. بررسی مدل EF Core
        var entityType = db.Model.FindEntityType(typeof(CoursePurchase));
        entityType.Should().NotBeNull();
        var ownership = entityType!.FindNavigation(nameof(CoursePurchase.Snapshot))!.TargetEntityType;
        var efIndex = ownership.GetIndexes()
            .FirstOrDefault(i => i.GetDatabaseName() == "IX_CoursePurchases_UserId_ExternalProductId");
        efIndex.Should().NotBeNull();
        efIndex!.IsUnique.Should().BeTrue();
        efIndex.Properties.Select(p => p.GetColumnName()).Should().Contain(["UserId", "ExternalProductId", "ItemType"]);

        // ۲. بررسی وجود واقعی در کاتالوگ دیتابیس پستگرس (pg_indexes)
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT indexname, indexdef FROM pg_indexes WHERE schemaname = current_schema() AND tablename = 'CoursePurchases' AND indexname = 'IX_CoursePurchases_UserId_ExternalProductId';";
        await using var reader = await cmd.ExecuteReaderAsync();
        var foundInPg = await reader.ReadAsync();
        foundInPg.Should().BeTrue();
        var indexDef = reader.GetString(1);
        indexDef.Should().Contain("UNIQUE INDEX");
        indexDef.Should().Contain("\"UserId\", \"ExternalProductId\", \"ItemType\"");
        await reader.CloseAsync();

        // ۳. بررسی رفتار عینی دیتابیس در ثبت تکراری (Unique Violation 23505)
        var courseId = Guid.NewGuid().ToString("N");
        var first = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create(courseId, "دوره آزمایشی", 100), FinancialScope.TarheElahi);
        db.Add(first);
        await db.SaveChangesAsync();

        var duplicate = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create(courseId, "دوره آزمایشی مجدد", 100), FinancialScope.TarheElahi);
        db.Add(duplicate);
        Func<Task> saveDuplicate = async () => await db.SaveChangesAsync();
        var ex = await saveDuplicate.Should().ThrowAsync<DbUpdateException>();
        var pgEx = ex.Which.InnerException.Should().BeOfType<PostgresException>().Which;
        pgEx.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        pgEx.ConstraintName.Should().Be("IX_CoursePurchases_UserId_ExternalProductId");
    }

    [CartPostgresFact]
    public async Task UnresolvedPaymentRetriesSameCartWithFreshQuoteAndRetainsOldTopUp()
    {
        var cart = await AwaitingTopUp();
        var previousTopUp = cart.TopUpRequestId!.Value;
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
            topUp!.OpenFinancialReview("case-unres", FinancialReviewReasonCodes.NoCallback);
            topUp.ResolveManualReview("case-unres", FinancialReviewOutcomeCodes.NoMatchingDeposit, null,
                new(Guid.NewGuid(), 1, new DateOnly(2026, 9, 30), false, null, null, null, null, null),
                Guid.NewGuid(), "حسابدار").IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
        }

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));

        // مسیر ۱: کاربر در حالی که سبد هنوز AwaitingTopUp است مستقیماً PrepareAsync را صدا می‌زند
        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        var preview = await service.PrepareAsync(
            _buyer.Id.Value, cart.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: cart.ReservationId);
        preview.IsSuccess.Should().BeTrue();
        preview.Value.CartId.Should().Be(cart.Id);
        preview.Value.PriceInNoor.Should().Be(270);

        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        current.ReservationId.Should().NotBe(cart.ReservationId);
        current.TopUpRequestId.Should().BeNull();
        (await TopUpIdsOfCartAsync(cart.Id)).Should().Contain(previousTopUp);

        // پرداخت تازه با شناسه و درگاه تازه
        var attempts = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default)));
        attempts.Should().OnlyContain(x => x.IsSuccess);
        var retryTopUpId = attempts[0].Value.TopUpRequestId;
        retryTopUpId.Should().NotBe(previousTopUp);

        using var verifyScope = _provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var retryTopUp = await verifyDb.Set<TopUpRequest>().FindAsync(new TopUpRequestId(retryTopUpId));
        retryTopUp!.ConfirmGateway("retry-bank-ref", "retry-rrn", "SEP").IsSuccess.Should().BeTrue();
        await verifyScope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(retryTopUp);

        current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        await service.ProcessAsync(current, default);
        (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("Paid");
        (await Financials()).Should().Be((.2m, 2, 270m, 0m));

        // پرداخت دیرهنگام شارژ قدیمی به صورت Verified نباید ثبت شود
        var oldTopUp = await verifyDb.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
        oldTopUp!.RecordGatewayResult("evt-late", "SEP", GatewayResultKinds.Verified, "late-ref", "late-rrn", "0", 10000, 10000, DateTime.UtcNow)
            .IsFailure.Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task ManuallyRefundedPaymentRetriesSameCartAndProtectsRefundRecord()
    {
        var cart = await AwaitingTopUp();
        var previousTopUp = cart.TopUpRequestId!.Value;
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
            topUp!.OpenFinancialReview("case-refund", FinancialReviewReasonCodes.NoCallback);
            topUp.ResolveManualReview("case-refund", FinancialReviewOutcomeCodes.ManualRefund, null,
                new(Guid.NewGuid(), 1, new DateOnly(2026, 9, 30), null, null, null, null, null, "refund-ref-123"),
                Guid.NewGuid(), "حسابدار").IsSuccess.Should().BeTrue();
            await db.SaveChangesAsync();
        }

        // مسیر ۲: بک‌گراند ProcessAsync ابتدا اجرا می‌شود و سبد را به Failed منتقل می‌کند
        using var recoveryScope = _provider.CreateScope();
        await recoveryScope.ServiceProvider.GetRequiredService<CartService>().ProcessAsync(cart, default);

        var failedCart = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        failedCart.Status.Should().Be(CartStatus.Failed);

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("a", "الف", 200, 0, 20, 180), new("b", "ب", 100, 0, 10, 90)])));

        using var serviceScope = _provider.CreateScope();
        var service = serviceScope.ServiceProvider.GetRequiredService<CartService>();
        var preview = await service.PrepareAsync(
            _buyer.Id.Value, cart.Id, [new CartItemInput("a"), new CartItemInput("b")], "OFF",
            replaceTarget: null, default, expectedReservationId: failedCart.ReservationId);
        preview.IsSuccess.Should().BeTrue();
        preview.Value.PriceInNoor.Should().Be(270);

        var current = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        current.ReservationId.Should().NotBe(cart.ReservationId);
        current.TopUpRequestId.Should().BeNull();
        (await TopUpIdsOfCartAsync(cart.Id)).Should().Contain(previousTopUp);

        var createRetry = await Store.CreateTopUpAsync(cart.Id, _buyer.Id.Value, default);
        createRetry.IsSuccess.Should().BeTrue();
        createRetry.Value.TopUpRequestId.Should().NotBe(previousTopUp);

        using var verifyScope = _provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var oldTopUp = await verifyDb.Set<TopUpRequest>().FindAsync(new TopUpRequestId(previousTopUp));
        oldTopUp!.ManualRefundReference.Should().Be("refund-ref-123");
        oldTopUp.Status.Should().Be(TopUpStatus.ManuallyRefunded);

        // پرداخت دیرهنگام برای شارژ با مرجع بازپرداخت دستی نامعتبر است و نباید پذیرفته شود
        oldTopUp.RecordGatewayResult("evt-late-refund", "SEP", GatewayResultKinds.Verified, "late-ref", "late-rrn", "0", 10000, 10000, DateTime.UtcNow)
            .IsFailure.Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task TwoConcurrentStoreCreatesForSameBuyer_EnforcesUniqueIndexWithCartConflict()
    {
        var first = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["a"], null, FinancialScope.TarheElahi);
        var second = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["b"], null, FinancialScope.TarheElahi);

        var results = await Task.WhenAll(Store.CreateAsync(first, default), Store.CreateAsync(second, default));

        results.Count(x => x.IsSuccess).Should().Be(1);
        results.Count(x => x.IsFailure && x.ErrorCode == CartErrorCodes.Conflict).Should().Be(1);

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var activeCount = await db.Set<Cart>()
            .CountAsync(x => x.BuyerId == _buyer.Id && x.ScopeId == FinancialScope.TarheElahi &&
                (x.Status == CartStatus.Preparing || x.Status == CartStatus.Ready || x.Status == CartStatus.AwaitingTopUp));
        activeCount.Should().Be(1);
    }

    [CartPostgresFact]
    public async Task TwoConcurrentPrepareAsyncCallsWithDifferentCartIds_LeaveSingleActiveCart()
    {
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .Returns<CartQuoteRequest, CancellationToken>(async (req, ct) =>
            {
                await Task.Delay(50, ct);
                return Result<CartQuote>.Success(new(
                    req.CartId,
                    req.BuyerExternalUserId,
                    req.CouponCode,
                    req.Items.Select(i => new CartQuoteItem(i.ExternalId, "دوره", 100, 0, 0, 100)).ToArray()));
            });

        var id1 = Guid.NewGuid();
        var id2 = Guid.NewGuid();

        var results = await Task.WhenAll(
            Task.Run(async () =>
            {
                using var s = _provider.CreateScope();
                return await s.ServiceProvider.GetRequiredService<CartService>().PrepareAsync(_buyer.Id.Value, id1, ["a"], null, default);
            }),
            Task.Run(async () =>
            {
                using var s = _provider.CreateScope();
                return await s.ServiceProvider.GetRequiredService<CartService>().PrepareAsync(_buyer.Id.Value, id2, ["b"], null, default);
            }));

        results.Should().ContainSingle(r => r.IsSuccess);
        results.Should().ContainSingle(r => r.IsFailure &&
            (r.ErrorCode == CartErrorCodes.ActiveCheckout || r.ErrorCode == CartErrorCodes.Conflict));

        using var verifyScope = _provider.CreateScope();
        var db = verifyScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var activeCarts = await db.Set<Cart>()
            .Where(x => x.BuyerId == _buyer.Id &&
                (x.Status == CartStatus.Preparing || x.Status == CartStatus.Ready || x.Status == CartStatus.AwaitingTopUp))
            .ToListAsync();
        activeCarts.Should().ContainSingle();
    }

    [CartPostgresFact]
    public async Task PrepareWithNewCartId_WhenStrapiReleaseFails_Returns503AndKeepsOldCartActive()
    {
        var oldCart = await Ready(["a"]);

        _pricing.Setup(x => x.TransitionAsync(
                It.Is<CartTransitionRequest>(r => r.CartId == oldCart.ReservationId),
                "release",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable));

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        var newId = Guid.NewGuid();

        var target = new CheckoutReplaceTarget("cart", oldCart.Id, ExpectedStatus: "Ready", ExpectedReservationId: oldCart.ReservationId);
        var failedReplace = await service.PrepareAsync(_buyer.Id.Value, newId, [new CartItemInput("b")], null, target, default);
        failedReplace.IsFailure.Should().BeTrue();
        failedReplace.ErrorCode.Should().Be(CartErrorCodes.Unavailable);

        var closedPendingRelease = (await Store.FindAsync(oldCart.Id, _buyer.Id.Value, default))!;
        closedPendingRelease.Status.Should().Be(CartStatus.Failed);
        closedPendingRelease.Synchronized.Should().BeFalse();
        (await Store.FindAsync(newId, _buyer.Id.Value, default)).Should().BeNull();
        _pricing.Verify(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Never);

        // بازیابی استرپی: تلاش مجدد آزادسازی را انجام داده و سبد تازه را آماده می‌کند
        _pricing.Setup(x => x.TransitionAsync(
                It.Is<CartTransitionRequest>(r => r.CartId == oldCart.ReservationId),
                "release",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new("b", "ب", 100, 0, 0, 100)])));

        var retryReplace = await service.PrepareAsync(_buyer.Id.Value, newId, [new CartItemInput("b")], null, target, default);
        retryReplace.IsSuccess.Should().BeTrue();
        var closedAfter = (await Store.FindAsync(oldCart.Id, _buyer.Id.Value, default))!;
        closedAfter.Status.Should().Be(CartStatus.Failed);
        closedAfter.Synchronized.Should().BeTrue();
        (await Store.FindAsync(newId, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Ready);
    }

    [CartPostgresFact]
    public async Task CancelReadyCart_WhenStrapiReleaseFails_KeepsCartActiveSoNextPrepareRetriesRelease()
    {
        var cart = await Ready(["a"]);

        _pricing.Setup(x => x.TransitionAsync(
                It.Is<CartTransitionRequest>(r => r.CartId == cart.ReservationId),
                "release",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable));

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        var cancelResult = await service.CancelAsync(_buyer.Id.Value, cart.Id, default);
        cancelResult.IsFailure.Should().BeTrue();
        cancelResult.ErrorCode.Should().Be(CartErrorCodes.Unavailable);

        var stillActive = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        stillActive.Status.Should().Be(CartStatus.Ready);

        // تلاش مجدد آماده‌سازی سبد تازه با بازیابی استرپی باید رزرو قبلی را آزاد کند
        _pricing.Setup(x => x.TransitionAsync(
                It.Is<CartTransitionRequest>(r => r.CartId == cart.ReservationId),
                "release",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new("b", "ب", 100, 0, 0, 100)])));

        var nextId = Guid.NewGuid();
        var nextPrepare = await service.PrepareAsync(
            _buyer.Id.Value, nextId, [new CartItemInput("b")], null, new("cart", cart.Id, ExpectedStatus: "Ready", ExpectedReservationId: cart.ReservationId), default);
        nextPrepare.IsSuccess.Should().BeTrue();
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Failed);
        _pricing.Verify(x => x.TransitionAsync(
            It.Is<CartTransitionRequest>(r => r.CartId == cart.ReservationId),
            "release",
            It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [CartPostgresFact]
    public async Task PrepareWithNewCartId_WhenExpiredReadyCartExists_ReleasesAndMarksOldExpiredFirst()
    {
        var stale = await Ready(["a"]);
        using (var dbScope = _provider.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var past = DateTime.UtcNow.AddMinutes(-45);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Carts\" SET \"ExpiresAtUtc\" = {past} WHERE \"Id\" = {stale.Id}");
        }

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new("b", "ب", 100, 0, 0, 100)])));

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        var nextId = Guid.NewGuid();
        var result = await service.PrepareAsync(
            _buyer.Id.Value, nextId, [new CartItemInput("b")], null, new("cart", stale.Id, ExpectedStatus: "Ready", ExpectedReservationId: stale.ReservationId), default);

        result.IsSuccess.Should().BeTrue();
        var oldAfter = (await Store.FindAsync(stale.Id, _buyer.Id.Value, default))!;
        oldAfter.Status.Should().Be(CartStatus.Expired);
        oldAfter.Synchronized.Should().BeTrue();
        _pricing.Verify(x => x.TransitionAsync(
            It.Is<CartTransitionRequest>(r => r.CartId == stale.ReservationId),
            "release",
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [CartPostgresFact]
    public async Task ReopeningFailedCart_WhileAnotherActiveCartExists_ClosesOtherCartOrConflictsOnDirectStoreReopen()
    {
        var failed = await Ready(["a"]);
        await Store.FailAsync(failed.Id, _buyer.Id.Value, false, failed.ReservationId, default);
        await Store.RecordSynchronizationAsync(failed.Id, _buyer.Id.Value, true, null, failed.ReservationId, default);

        var active = await Ready(["b"]);

        // فراخوانی مستقیم Store.ReopenAsync بدون پاک‌سازی سبد فعال دیگر به 23505 -> CART_CONFLICT می‌خورد
        var directReopen = await Store.ReopenAsync(failed.Id, _buyer.Id.Value, failed.ReservationId, default);
        directReopen.IsFailure.Should().BeTrue();
        directReopen.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        // از طریق CartService.PrepareAsync ابتدا active آزاد و بسته شده و failed بازگشایی می‌شود
        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new("a", "الف", 100, 0, 0, 100)])));

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        var reopened = await service.PrepareAsync(
            _buyer.Id.Value, failed.Id, [new CartItemInput("a")], "OFF",
            new("cart", active.Id, ExpectedStatus: "Ready", ExpectedReservationId: active.ReservationId),
            default,
            expectedReservationId: failed.ReservationId);

        reopened.IsSuccess.Should().BeTrue();
        reopened.Value.Status.Should().Be("Ready");
        (await Store.FindAsync(active.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Failed);
        (await Store.FindAsync(failed.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Ready);
    }

    [CartPostgresFact]
    public async Task PrepareWithNewCartId_WhenActiveCartHasConfirmedTopUp_BlocksWithCartConflictAndFinalizesOldCart()
    {
        var cart = await AwaitingTopUp();
        await ConfirmTopUp(cart);

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        var newId = Guid.NewGuid();

        var blocked = await service.PrepareAsync(
            _buyer.Id.Value, newId, [new CartItemInput("c")], null,
            new("cart", cart.Id, ExpectedStatus: "AwaitingTopUp", ExpectedTopUpRequestId: cart.TopUpRequestId, ExpectedReservationId: cart.ReservationId), default);
        blocked.IsFailure.Should().BeTrue();
        blocked.ErrorCode.Should().Be(CartErrorCodes.Conflict);

        var oldAfter = (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!;
        oldAfter.Status.Should().Be(CartStatus.AwaitingTopUp);
        _pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()), Times.Never);

        await service.ProcessAsync(oldAfter, default);
        (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value.Status.Should().Be("Paid");
    }

    [CartPostgresFact]
    public Task PrepareWithNewCartId_WhenActiveCartTopUpIsPending_ClosesOldCartAndLateConfirmOnlyCreditsWallet() =>
        AssertAwaitingTopUpSwitchAsync("Pending");

    [CartPostgresFact]
    public Task PrepareWithNewCartId_WhenActiveCartTopUpIsUnderReview_ClosesOldCartAndLateConfirmOnlyCreditsWallet() =>
        AssertAwaitingTopUpSwitchAsync("UnderReview");

    [CartPostgresFact]
    public Task PrepareWithNewCartId_WhenActiveCartTopUpIsRejected_ClosesOldCartAndPreparesNewCart() =>
        AssertAwaitingTopUpSwitchAsync("Rejected");

    private async Task AssertAwaitingTopUpSwitchAsync(string topUpCase)
    {
        var oldCart = await AwaitingTopUp();
        var oldTopUpId = oldCart.TopUpRequestId!.Value;

        if (topUpCase != "Pending")
        {
            using var setupScope = _provider.CreateScope();
            var db = setupScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var topUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(oldTopUpId));
            if (topUpCase == "UnderReview")
            {
                topUp!.RecordGatewayResult("evt-switch-ur", "SEP", GatewayResultKinds.Unknown, "ref-u", "rrn-u", "-2", 10000, 10000, DateTime.UtcNow);
            }
            else if (topUpCase == "Rejected")
            {
                topUp!.CancelGateway("SEP", "لغو قطعی درگاه");
            }
            await db.SaveChangesAsync();
        }

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(
                new(req.CartId, req.BuyerExternalUserId, req.CouponCode, [new("new-course", "دوره جدید", 50, 0, 0, 50)])));

        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();
        var newId = Guid.NewGuid();
        var prepared = await service.PrepareAsync(
            _buyer.Id.Value, newId, [new CartItemInput("new-course")], null,
            new("cart", oldCart.Id, ExpectedStatus: "AwaitingTopUp", ExpectedTopUpRequestId: oldTopUpId, ExpectedReservationId: oldCart.ReservationId), default);

        prepared.IsSuccess.Should().BeTrue();
        prepared.Value.CartId.Should().Be(newId);
        var closedOld = (await Store.FindAsync(oldCart.Id, _buyer.Id.Value, default))!;
        closedOld.Status.Should().Be(CartStatus.Failed);
        closedOld.Synchronized.Should().BeTrue();

        _pricing.Verify(x => x.TransitionAsync(
            It.Is<CartTransitionRequest>(r => r.CartId == oldCart.ReservationId),
            "release",
            It.IsAny<CancellationToken>()), Times.Once);

        // تأیید دیرهنگام شارژ قدیمی در حالت Pending/UnderReview فقط موجودی کیف پول را شارژ می‌کند
        if (topUpCase is "Pending" or "UnderReview")
        {
            var before = await Financials();
            using (var lateScope = _provider.CreateScope())
            {
                var db = lateScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                var oldTopUp = await db.Set<TopUpRequest>().FindAsync(new TopUpRequestId(oldTopUpId));
                oldTopUp!.ConfirmGateway($"late-bank-{topUpCase}", $"late-rrn-{topUpCase}", "SEP").IsSuccess.Should().BeTrue();
                await lateScope.ServiceProvider.GetRequiredService<ITopUpSettlementService>().SettleAsync(oldTopUp);
            }

            await service.ProcessAsync(closedOld, default);
            var after = await Financials();
            after.Purchases.Should().Be(before.Purchases);
            after.Debit.Should().Be(before.Debit);
            after.Balance.Should().Be(before.Balance + 169m);
            (await Store.FindAsync(oldCart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Failed);
        }
    }

    [CartPostgresFact]
    public async Task CloseReplacedCartAsync_NeverOverwritesPaidCartToFailed()
    {
        var cart = await Ready(["a"]);
        (await Store.PayAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, default)).IsSuccess.Should().BeTrue();

        var result = await Store.CloseReplacedCartAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, expired: false, default);
        result.IsSuccess.Should().BeTrue();
        (await Store.FindAsync(cart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Paid);
    }

    [CartPostgresFact]
    public async Task GetActiveAsync_IsStrictlyReadOnly_ExposesAddressVersionAndExcludesAdminOrders()
    {
        using var scope = _provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<CartService>();

        (await service.GetActiveAsync(_buyer.Id.Value, default)).Value.Should().BeNull();

        // سفارش دستی ادمین در سبد فعال خریدار برنمی‌گردد
        var adminCart = Cart.CreateAdminOrder(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("admin-c", ProductItemType.Course, 1)], Guid.NewGuid(), null, FinancialScope.TarheElahi);
        (await Store.CreateAsync(adminCart, default)).IsSuccess.Should().BeTrue();
        (await service.GetActiveAsync(_buyer.Id.Value, default)).Value.Should().BeNull();

        var buyerCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("book", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        (await Store.CreateAsync(buyerCart, default)).IsSuccess.Should().BeTrue();
        var address = new ShippingAddress("sha-addr-v1", "ProvinceA", "CityA", null, "StreetA 1000", "RecipientA", "09120000001", "city-a");
        buyerCart = await Store.SetQuoteAsync(buyerCart.Id, _buyer.Id.Value,
            [new("book", "Book", 50, 0, 0, 50, ProductItemType.Product, null, 1)],
            0m, null, address, "ramsar", "رامسر", null, buyerCart.ReservationId, default);

        // منقضی شدن زمان سبد نباید توسط GET تغییر داده شود
        using (var dbScope = _provider.CreateScope())
        {
            var db = dbScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var past = DateTime.UtcNow.AddMinutes(-10);
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE \"Carts\" SET \"ExpiresAtUtc\" = {past} WHERE \"Id\" = {buyerCart.Id}");
        }

        var activeResult = await service.GetActiveAsync(_buyer.Id.Value, default);
        activeResult.IsSuccess.Should().BeTrue();
        var active = activeResult.Value;
        active.Should().NotBeNull();
        active!.CartId.Should().Be(buyerCart.Id);
        active.Status.Should().Be("Ready");
        active.AddressVersion.Should().Be("sha-addr-v1");
        (await Store.FindAsync(buyerCart.Id, _buyer.Id.Value, default))!.Status.Should().Be(CartStatus.Ready);
        _pricing.VerifyNoOtherCalls();
    }

    [CartPostgresFact]
    public async Task SingleActiveCartMigration_CleansUpDuplicatesWithAwaitingTopUpPriorityAndCreatesUniqueIndex()
    {
        const string previousMigration = "20261128093417_AddPhysicalProductPurchaseReferenceRateSnapshot";
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync(previousMigration);

        var readyNewer = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["r"], null, FinancialScope.TarheElahi);
        readyNewer.SetQuote([new("r", "Ready", 100, 0, 0, 100)]);
        var expiredPreparing = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["p"], null, FinancialScope.TarheElahi);
        var awaitingOlder = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ["a"], null, FinancialScope.TarheElahi);
        awaitingOlder.SetQuote([new("a", "Awaiting", 100, 0, 0, 100)]);
        var confirmedTopUp = TopUpRequest.CreateGateway(_buyer.Id, 100, 1000, FinancialScope.TarheElahi);
        confirmedTopUp.AttachToCart(awaitingOlder.Id);
        confirmedTopUp.ConfirmGateway("mig-tx-1", "mig-rrn-1", "SEP").IsSuccess.Should().BeTrue();
        awaitingOlder.AwaitTopUp(confirmedTopUp.Id.Value);

        var adminReady = Cart.CreateAdminOrder(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("adm", ProductItemType.Course, 1)], Guid.NewGuid(), null, FinancialScope.TarheElahi);
        adminReady.SetQuote([new("adm", "Admin", 50, 0, 0, 50)]);

        var now = DateTime.UtcNow;
        var past = now.AddMinutes(-45);
        await InsertLegacyCartRowAsync(db, readyNewer.Id, _buyer.Id.Value, _buyer.ExternalUserId, ["1:course:r"], "Ready", null, null, null, now, now.AddMinutes(30), now);
        await InsertLegacyCartRowAsync(db, expiredPreparing.Id, _buyer.Id.Value, _buyer.ExternalUserId, ["1:course:p"], "Preparing", null, null, null, past, past.AddMinutes(30), past);
        await InsertLegacyCartRowAsync(db, awaitingOlder.Id, _buyer.Id.Value, _buyer.ExternalUserId, ["1:course:a"], "Preparing", null, null, null, now.AddMinutes(-5), now.AddMinutes(25), now.AddMinutes(-5));
        await InsertLegacyTopUpRowAsync(db, confirmedTopUp, now);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE \"Carts\" SET \"Status\" = 'AwaitingTopUp', \"TopUpRequestId\" = {confirmedTopUp.Id.Value} WHERE \"Id\" = {awaitingOlder.Id}");
        await InsertLegacyCartRowAsync(db, adminReady.Id, _buyer.Id.Value, _buyer.ExternalUserId, ["1:course:adm"], "Ready", null, adminReady.CreatedByAdminUserId, null, now, now.AddMinutes(30), now);

        await migrator.MigrateAsync();

        var afterAwaiting = await db.Set<Cart>().AsNoTracking().SingleAsync(x => x.Id == awaitingOlder.Id);
        var afterReady = await db.Set<Cart>().AsNoTracking().SingleAsync(x => x.Id == readyNewer.Id);
        var afterExpired = await db.Set<Cart>().AsNoTracking().SingleAsync(x => x.Id == expiredPreparing.Id);
        var afterAdmin = await db.Set<Cart>().AsNoTracking().SingleAsync(x => x.Id == adminReady.Id);

        afterAwaiting.Status.Should().Be(CartStatus.AwaitingTopUp);
        afterReady.Status.Should().Be(CartStatus.Failed);
        afterExpired.Status.Should().Be(CartStatus.Expired);
        afterAdmin.Status.Should().Be(CartStatus.Ready);

        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
        {
            await connection.OpenAsync();
        }
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT indexdef FROM pg_indexes WHERE schemaname = current_schema() AND tablename = 'Carts' AND indexname = 'IX_Carts_Active_BuyerId_ScopeId';";
        var indexDef = (string?)await cmd.ExecuteScalarAsync();
        indexDef.Should().NotBeNull();
        indexDef.Should().Contain("UNIQUE INDEX");
        indexDef.Should().Contain("\"CreatedByAdminUserId\" IS NULL");
    }

    private static Task InsertLegacyCartRowAsync(
        ApplicationDbContext db,
        Guid id,
        Guid buyerId,
        string buyerExternalUserId,
        string[] signatures,
        string status,
        Guid? topUpRequestId,
        Guid? createdByAdminUserId,
        string? adminFreeReason,
        DateTime createdAtUtc,
        DateTime expiresAtUtc,
        DateTime updatedAtUtc) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "Carts" (
                "Id", "ScopeId", "BuyerId", "BuyerExternalUserId", "RequestedItemSignatures",
                "ItemDiscountInNoor", "CouponDiscountInNoor", "ShippingAmountInNoor",
                "Status", "TopUpRequestId", "ReservationId", "Synchronized", "SyncAttempts",
                "CreatedAtUtc", "ExpiresAtUtc", "UpdatedAtUtc", "CreatedByAdminUserId", "AdminFreeReason"
            ) VALUES (
                {id}, {FinancialScope.TarheElahi}, {buyerId}, {buyerExternalUserId}, {signatures},
                0, 0, 0,
                {status}, {topUpRequestId}, {id}, false, 0,
                {createdAtUtc}, {expiresAtUtc}, {updatedAtUtc}, {createdByAdminUserId}, {adminFreeReason}
            );
            """);

    private static Task InsertLegacyTopUpRowAsync(
        ApplicationDbContext db,
        TopUpRequest topUp,
        DateTime createdAtUtc) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "TopUpRequests" (
                "Id", "UserId", "ScopeId", "CartId", "AmountNoor", "AmountRial",
                "PaymentMethod", "ClientReferenceCode", "Status",
                "ExternalTransactionId", "BankReferenceNumber", "GatewayName", "ConfirmedAtUtc",
                "IsExceptionalConfirmation", "PendingItems", "ReviewAudit", "ReviewRevision", "CreatedAtUtc"
            ) VALUES (
                {topUp.Id.Value}, {topUp.UserId.Value}, {topUp.ScopeId}, {topUp.CartId}, {topUp.AmountNoor}, {topUp.AmountRial},
                {topUp.PaymentMethod.ToString()}, {topUp.ClientReferenceCode}, {topUp.Status.ToString()},
                {topUp.ExternalTransactionId}, {topUp.BankReferenceNumber}, {topUp.GatewayName}, {topUp.ConfirmedAtUtc},
                {topUp.IsExceptionalConfirmation}, '[]'::jsonb, '[]'::jsonb, {topUp.ReviewRevision}, {createdAtUtc}
            );
            """);

    private static Task SetLegacySystemSettingAsync(
        ApplicationDbContext db,
        string key,
        string value,
        DateTime updatedAtUtc) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "SystemSettings" ("Key", "Value", "UpdatedAtUtc")
            VALUES ({key}, {value}, {updatedAtUtc})
            ON CONFLICT ("Key") DO UPDATE
            SET "Value" = EXCLUDED."Value",
                "UpdatedAtUtc" = EXCLUDED."UpdatedAtUtc";
            """);
}
