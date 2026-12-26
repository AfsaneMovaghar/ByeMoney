using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Application.Modules.Purchases.Interfaces;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Settings;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using FluentAssertions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class CartRefreshTests
{
    private readonly Mock<ICartStore> _store = new();
    private readonly Mock<ICartPricingClient> _pricing = new();
    private readonly User _buyer = User.CreateInitial("buyer");
    private CartService Service()
    {
        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(_buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_buyer);
        var settings = new Mock<ISystemSettingRepository>();
        settings.Setup(x => x.GetRialToNoorConversionRateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(137);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>())).ReturnsAsync("137");
        return new(_store.Object, _pricing.Object, users.Object, Mock.Of<IWalletRepository>(), settings.Object,
            Mock.Of<ICoursePurchaseRepository>(), Mock.Of<ITopUpRequestRepository>());
    }
    private Cart Ready()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer", ["course"], null, FinancialScope.TarheElahi);
        cart.SetQuote([new("course", "دوره", 105, 0, 0, 105)]);
        _store.Setup(x => x.CreateAsync(It.IsAny<Cart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Cart>.Success(cart));
        _store.Setup(x => x.FindAsync(cart.Id, _buyer.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(cart);
        return cart;
    }
    [Fact]
    public async Task ReopeningReadyCartRejectsDeletedCourseBeforeAnyPayment()
    {
        var cart = Ready();
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
        var result = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, ["course"], null, default);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        _pricing.Verify(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Never);
        _store.Verify(x => x.PayAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()), Times.Never);
    }
    [Fact]
    public async Task ReopeningAvailableCartPreservesFrozenPrice()
    {
        var cart = Ready();
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());
        var result = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, ["course"], null, default);
        result.Value.PriceInNoor.Should().Be(105);
        result.Value.Items.Single().PriceInNoor.Should().Be(105);
        _pricing.Verify(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }
    [Fact]
    public async Task CatalogOutageDoesNotInvalidateReservationOrPermitPayment()
    {
        var cart = Ready();
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable));
        var result = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, ["course"], null, default);
        result.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        cart.Status.Should().Be(CartStatus.Ready);
        _store.Verify(x => x.FailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }
    [Fact]
    public async Task CartAwaitingBankResultIsReturnedWithoutRepricing()
    {
        var cart = Ready(); cart.AwaitTopUp(Guid.NewGuid());
        var result = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, ["course"], null, default);
        result.Value.Status.Should().Be("AwaitingTopUp");
        result.Value.PriceInNoor.Should().Be(105);
        _pricing.VerifyNoOtherCalls();
    }
    [Fact]
    public async Task CartResponseKeepsCoursePricesFixedAndDiscountsOnlyOnCart()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer", ["a", "b"], "OFF", FinancialScope.TarheElahi);
        cart.SetQuote([new("a", "الف", 105, 5, 11, 89), new("b", "ب", 105, 0, 10, 95)]);
        _store.Setup(x => x.FindAsync(cart.Id, _buyer.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(cart);

        var response = (await Service().GetAsync(_buyer.Id.Value, cart.Id, default)).Value;

        response.Items.Select(x => x.PriceInNoor).Should().Equal(105m, 105m);
        response.OriginalTotalInNoor.Should().Be(210);
        response.ItemDiscountInNoor.Should().Be(5);
        response.CouponDiscountInNoor.Should().Be(21);
        response.PriceInNoor.Should().Be(184);
        response.ShortfallInNoor.Should().Be(184);

        var json = System.Text.Json.JsonSerializer.SerializeToElement(response,
            new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        foreach (var course in json.GetProperty("items").EnumerateArray())
        {
            course.TryGetProperty("basePriceInNoor", out _).Should().BeFalse();
            course.TryGetProperty("itemDiscountInNoor", out _).Should().BeFalse();
            course.TryGetProperty("couponDiscountInNoor", out _).Should().BeFalse();
        }
    }

    [Fact]
    public async Task FailedReleasePreventsClaimingThatCancellationCompleted()
    {
        var cart = Ready(); cart.Fail();
        _store.Setup(x => x.CancelAsync(cart.Id, _buyer.Id.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Cart>.Success(cart));
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable));
        (await Service().CancelAsync(_buyer.Id.Value, cart.Id, default)).ErrorCode.Should().Be(CartErrorCodes.Unavailable);
    }

    [Fact]
    public async Task FailedReleaseOnReadyCartDoesNotCallStoreCancelOrFail()
    {
        var cart = Ready();
        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable));

        var result = await Service().CancelAsync(_buyer.Id.Value, cart.Id, default);

        result.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        cart.Status.Should().Be(CartStatus.Ready);
        _store.Verify(x => x.CancelAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CartAwaitingTopUp_WithUnknownResultAndReviewCase_ExposesUnderReviewStatus()
    {
        var topUp = TopUpRequest.CreateGateway(new UserId(_buyer.Id.Value), 105m, 137m, FinancialScope.TarheElahi);
        topUp.RecordGatewayResult("evt-1", "SEP", GatewayResultKinds.Unknown, null, null, "-6", 14385m, 14385m, DateTime.UtcNow);
        topUp.OpenFinancialReview("case-cart-1", "VERIFY_UNKNOWN");

        var topUps = new Mock<ITopUpRequestRepository>();
        topUps.Setup(x => x.GetByIdAsync(topUp.Id, It.IsAny<CancellationToken>())).ReturnsAsync(topUp);

        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer", ["course"], null, FinancialScope.TarheElahi);
        cart.SetQuote([new("course", "دوره", 105, 0, 0, 105)]);
        cart.AwaitTopUp(topUp.Id.Value);

        _store.Setup(x => x.FindAsync(cart.Id, _buyer.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(cart);

        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(_buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_buyer);
        var settings = new Mock<ISystemSettingRepository>();
        settings.Setup(x => x.GetRialToNoorConversionRateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(137);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>())).ReturnsAsync("137");

        var service = new CartService(_store.Object, _pricing.Object, users.Object,
            Mock.Of<IWalletRepository>(), settings.Object, Mock.Of<ICoursePurchaseRepository>(), topUps.Object);

        var response = (await service.GetAsync(_buyer.Id.Value, cart.Id, default)).Value;

        response.Status.Should().Be("AwaitingTopUp");
        response.TopUpStatus.Should().Be("UnderReview");
        response.IsUnderReview.Should().BeTrue();
        response.ReviewCaseId.Should().Be("case-cart-1");
        response.ReviewReasonCode.Should().Be("VERIFY_UNKNOWN");
        response.GatewayResultKind.Should().Be(GatewayResultKinds.Unknown);
    }

    [Fact]
    public async Task CartAwaitingTopUp_WhenTopUpIsUnresolved_TransitionsToFailedAndReopensCart()
    {
        var topUp = TopUpRequest.CreateGateway(new UserId(_buyer.Id.Value), 105m, 137m, FinancialScope.TarheElahi);
        topUp.OpenFinancialReview("case-1", FinancialReviewReasonCodes.NoCallback);
        topUp.ResolveManualReview("case-1", FinancialReviewOutcomeCodes.NoMatchingDeposit, null,
            new(Guid.NewGuid(), 1, new DateOnly(2026, 9, 30), false, null, null, null, null, null),
            Guid.NewGuid(), "حسابدار");

        var topUps = new Mock<ITopUpRequestRepository>();
        topUps.Setup(x => x.GetByIdAsync(topUp.Id, It.IsAny<CancellationToken>())).ReturnsAsync(topUp);

        var cart = Ready();
        cart.AwaitTopUp(topUp.Id.Value);

        _store.Setup(x => x.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, It.IsAny<CancellationToken>()))
            .Callback(() => cart.Fail(false))
            .Returns(Task.CompletedTask);

        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        _store.Setup(x => x.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => cart.RecordSynchronization(true, null))
            .Returns(Task.CompletedTask);

        _store.Setup(x => x.ReopenAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, It.IsAny<CancellationToken>()))
            .Callback(() => cart.Reopen())
            .ReturnsAsync(Result<Cart>.Success(cart));

        _store.Setup(x => x.SetQuoteAsync(cart.Id, _buyer.Id.Value, It.IsAny<IReadOnlyList<CartQuoteItem>>(), It.IsAny<decimal>(), It.IsAny<string?>(), It.IsAny<ShippingAddress?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, Guid _, IReadOnlyList<CartQuoteItem> items, decimal sAmt, string? sRule, ShippingAddress? addr, string? originId, string? originLabel, int? originCityId, Guid _, CancellationToken _) => cart.SetQuote(items, sAmt, sRule, addr, originId, originLabel, originCityId))
            .ReturnsAsync(cart);

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("course", "دوره", 105, 0, 0, 105)])));

        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(_buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_buyer);
        var settings = new Mock<ISystemSettingRepository>();
        settings.Setup(x => x.GetRialToNoorConversionRateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(137);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>())).ReturnsAsync("137");

        var service = new CartService(_store.Object, _pricing.Object, users.Object,
            Mock.Of<IWalletRepository>(), settings.Object, Mock.Of<ICoursePurchaseRepository>(), topUps.Object);

        var result = await service.PrepareAsync(_buyer.Id.Value, cart.Id, [new("course", ProductItemType.Course, 1)], null, null, default, expectedReservationId: cart.ReservationId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Ready");
        cart.TopUpRequestId.Should().BeNull();
        _store.Verify(x => x.FailAsync(cart.Id, _buyer.Id.Value, false, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        _store.Verify(x => x.ReopenAsync(cart.Id, _buyer.Id.Value, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CartAwaitingTopUp_WhenTopUpIsManuallyRefunded_TransitionsToFailedAndReopensCart()
    {
        var topUp = TopUpRequest.CreateGateway(new UserId(_buyer.Id.Value), 105m, 137m, FinancialScope.TarheElahi);
        topUp.OpenFinancialReview("case-2", FinancialReviewReasonCodes.NoCallback);
        topUp.ResolveManualReview("case-2", FinancialReviewOutcomeCodes.ManualRefund, null,
            new(Guid.NewGuid(), 1, new DateOnly(2026, 9, 30), null, null, null, null, null, "refund-123"),
            Guid.NewGuid(), "حسابدار");

        var topUps = new Mock<ITopUpRequestRepository>();
        topUps.Setup(x => x.GetByIdAsync(topUp.Id, It.IsAny<CancellationToken>())).ReturnsAsync(topUp);

        var cart = Ready();
        cart.AwaitTopUp(topUp.Id.Value);

        _store.Setup(x => x.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, It.IsAny<CancellationToken>()))
            .Callback(() => cart.Fail(false))
            .Returns(Task.CompletedTask);

        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "release", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        _store.Setup(x => x.RecordSynchronizationAsync(cart.Id, _buyer.Id.Value, true, null, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => cart.RecordSynchronization(true, null))
            .Returns(Task.CompletedTask);

        _store.Setup(x => x.ReopenAsync(cart.Id, _buyer.Id.Value, cart.ReservationId, It.IsAny<CancellationToken>()))
            .Callback(() => cart.Reopen())
            .ReturnsAsync(Result<Cart>.Success(cart));

        _store.Setup(x => x.SetQuoteAsync(cart.Id, _buyer.Id.Value, It.IsAny<IReadOnlyList<CartQuoteItem>>(), It.IsAny<decimal>(), It.IsAny<string?>(), It.IsAny<ShippingAddress?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, Guid _, IReadOnlyList<CartQuoteItem> items, decimal sAmt, string? sRule, ShippingAddress? addr, string? originId, string? originLabel, int? originCityId, Guid _, CancellationToken _) => cart.SetQuote(items, sAmt, sRule, addr, originId, originLabel, originCityId))
            .ReturnsAsync(cart);

        _pricing.Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest request, CancellationToken _) => Result<CartQuote>.Success(
                new(request.CartId, request.BuyerExternalUserId, request.CouponCode,
                    [new("course", "دوره", 105, 0, 0, 105)])));

        var users = new Mock<IUserRepository>();
        users.Setup(x => x.GetByIdAsync(_buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_buyer);
        var settings = new Mock<ISystemSettingRepository>();
        settings.Setup(x => x.GetRialToNoorConversionRateAsync(It.IsAny<CancellationToken>())).ReturnsAsync(137);
        settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>())).ReturnsAsync("137");

        var service = new CartService(_store.Object, _pricing.Object, users.Object,
            Mock.Of<IWalletRepository>(), settings.Object, Mock.Of<ICoursePurchaseRepository>(), topUps.Object);

        var result = await service.PrepareAsync(_buyer.Id.Value, cart.Id, [new("course", ProductItemType.Course, 1)], null, null, default, expectedReservationId: cart.ReservationId);

        result.IsSuccess.Should().BeTrue();
        result.Value.Status.Should().Be("Ready");
        cart.TopUpRequestId.Should().BeNull();
        _store.Verify(x => x.FailAsync(cart.Id, _buyer.Id.Value, false, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
        _store.Verify(x => x.ReopenAsync(cart.Id, _buyer.Id.Value, It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ProcessAsync_WhenTopUpIsExceptionalConfirmation_FailsCartAndDoesNotPurchase()
    {
        var topUp = TopUpRequest.CreateGateway(new UserId(_buyer.Id.Value), 105m, 137m, FinancialScope.TarheElahi);
        topUp.Reject("cancelled");
        topUp.RecordGatewayResult("evt-cart-exc", "SEP", GatewayResultKinds.Verified, "tx-cart-exc", "rrn-cart-exc", "0", 14385m, 14385m, DateTime.UtcNow);
        topUp.OpenFinancialReview("case-cart-exc", FinancialReviewReasonCodes.BankConflict);
        var evidence = new FinancialReviewEvidence(
            OperationId: Guid.NewGuid(),
            ExpectedRevision: 1,
            CheckedReportDate: DateOnly.FromDateTime(DateTime.UtcNow),
            MatchingDepositFound: true,
            DepositReference: "dep-cart-exc",
            DepositDate: DateOnly.FromDateTime(DateTime.UtcNow),
            DepositAmountRial: 14385m,
            Note: "Exceptional deposit",
            ManualRefundReference: null);
        topUp.ResolveManualReview("case-cart-exc", FinancialReviewOutcomeCodes.ConfirmedExceptional, "dep-cart-exc", evidence, Guid.NewGuid(), "Admin");

        var topUps = new Mock<ITopUpRequestRepository>();
        topUps.Setup(x => x.GetByIdAsync(topUp.Id, It.IsAny<CancellationToken>())).ReturnsAsync(topUp);

        var cart = Ready();
        cart.AwaitTopUp(topUp.Id.Value);

        var purchases = new Mock<ICoursePurchaseRepository>();
        var service = new CartService(_store.Object, _pricing.Object, Mock.Of<IUserRepository>(),
            Mock.Of<IWalletRepository>(), Mock.Of<ISystemSettingRepository>(), purchases.Object, topUps.Object);

        await service.ProcessAsync(cart, default);

        _store.Verify(x => x.FailAsync(cart.Id, _buyer.Id.Value, false, cart.ReservationId, It.IsAny<CancellationToken>()), Times.Once);
        purchases.Verify(x => x.AddAsync(It.IsAny<CoursePurchase>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PrepareAsync_FreezesRequestPostexPackaging_AndUpdatesOnReopen()
    {
        CartItemInput[] items = [new("prod-1", ProductItemType.Product, 1)];
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer", items, null, FinancialScope.TarheElahi);
        var address = new ShippingAddress("v1", "تهران", "تهران", "1234567890", "خیابان ۱", "خریدار", "09120000000", "city-1");
        CartQuoteItem[] quoteItems = [new("prod-1", "کالا", 100m, 0m, 0m, 100m, ProductItemType.Product, null, 1)];

        _store.Setup(x => x.AcquireBuyerPrepareLockAsync(_buyer.Id.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NoopDisposable.Instance);
        _store.Setup(x => x.CreateAsync(It.IsAny<Cart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Cart>.Success(cart));
        _store.Setup(x => x.FindAsync(cart.Id, _buyer.Id.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(cart);
        _store.Setup(x => x.ReopenAsync(cart.Id, _buyer.Id.Value, It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback(() => cart.Reopen())
            .ReturnsAsync(() => Result<Cart>.Success(cart));
        _store.Setup(x => x.SetQuoteAsync(
                cart.Id, _buyer.Id.Value,
                It.IsAny<IReadOnlyList<CartQuoteItem>>(), It.IsAny<decimal>(), It.IsAny<string?>(),
                It.IsAny<ShippingAddress?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<decimal?>(), It.IsAny<decimal?>(), It.IsAny<bool>(),
                It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, Guid _, IReadOnlyList<CartQuoteItem> qItems, decimal sAmt, string? sRule,
                ShippingAddress? addr, string? oId, string? oLbl, int? oCity,
                decimal? pkgAmt, decimal? estIrr, bool reqPkg, Guid _, CancellationToken _) =>
                cart.SetQuote(qItems, sAmt, sRule, addr, oId, oLbl, oCity, pkgAmt, estIrr, reqPkg))
            .ReturnsAsync(cart);
        _store.Setup(x => x.SetQuoteAsync(
                cart.Id, _buyer.Id.Value,
                It.IsAny<IReadOnlyList<CartQuoteItem>>(), It.IsAny<decimal>(), It.IsAny<string?>(),
                It.IsAny<ShippingAddress?>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<int?>(),
                It.IsAny<decimal?>(), It.IsAny<decimal?>(),
                It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Callback((Guid _, Guid _, IReadOnlyList<CartQuoteItem> qItems, decimal sAmt, string? sRule,
                ShippingAddress? addr, string? oId, string? oLbl, int? oCity,
                decimal? pkgAmt, decimal? estIrr, Guid _, CancellationToken _) =>
                cart.SetQuote(qItems, sAmt, sRule, addr, oId, oLbl, oCity, pkgAmt, estIrr))
            .ReturnsAsync(cart);

        _pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        _pricing.SetupSequence(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartQuote>.Success(new CartQuote(
                cart.ReservationId, "buyer", null, quoteItems,
                OriginalTotalInNoor: 100m, ShippingAmountInNoor: 10m, ShippingRuleLabel: "برآورد پستکس",
                PriceInNoor: 110m, ShippingAddress: address, ShippingOriginId: "ramsar",
                PackagingAmountInNoor: 0m, EstimatedCarrierCostIrr: 500_000m,
                RequestPostexPackaging: true)))
            .ReturnsAsync(() => Result<CartQuote>.Success(new CartQuote(
                cart.ReservationId, "buyer", null, quoteItems,
                OriginalTotalInNoor: 100m, ShippingAmountInNoor: 15m, ShippingRuleLabel: "ارسال ثابت داخلی",
                PriceInNoor: 115m, ShippingAddress: address, ShippingOriginId: "ramsar",
                PackagingAmountInNoor: 5m, EstimatedCarrierCostIrr: null,
                RequestPostexPackaging: false)));

        var first = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, items, null, default);
        first.IsSuccess.Should().BeTrue();
        cart.RequestPostexPackaging.Should().BeTrue();

        cart.Fail();
        cart.RecordSynchronization(true, null);

        var second = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, items, null, null, default, expectedReservationId: cart.ReservationId);
        second.IsSuccess.Should().BeTrue();
        cart.RequestPostexPackaging.Should().BeFalse();
        cart.PackagingAmountInNoor.Should().Be(5m);
    }

    [Fact]
    public async Task PaidCart_PreservesFrozenRequestPostexPackaging_AndCannotBeMutated()
    {
        CartItemInput[] items = [new("prod-1", ProductItemType.Product, 1)];
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer", items, null, FinancialScope.TarheElahi);
        var address = new ShippingAddress("v1", "تهران", "تهران", "1234567890", "خیابان ۱", "خریدار", "09120000000", "city-1");
        CartQuoteItem[] quoteItems = [new("prod-1", "کالا", 100m, 0m, 0m, 100m, ProductItemType.Product, null, 1)];
        cart.SetQuote(quoteItems, 10m, "برآورد پستکس", address, "ramsar", "رامسر", null, 0m, 500_000m, requestPostexPackaging: true);
        cart.MarkPaid();

        cart.SetQuote(quoteItems, 0m, "ارسال رایگان", address, "ramsar", "رامسر", null, 0m, null, requestPostexPackaging: false);
        cart.RequestPostexPackaging.Should().BeTrue();

        var reopen = () => cart.Reopen();
        reopen.Should().Throw<InvalidOperationException>();
        cart.RequestPostexPackaging.Should().BeTrue();

        _store.Setup(x => x.AcquireBuyerPrepareLockAsync(_buyer.Id.Value, It.IsAny<CancellationToken>()))
            .ReturnsAsync(NoopDisposable.Instance);
        _store.Setup(x => x.CreateAsync(It.IsAny<Cart>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<Cart>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));

        var result = await Service().PrepareAsync(_buyer.Id.Value, cart.Id, items, null, default);
        result.IsFailure.Should().BeTrue();
        cart.RequestPostexPackaging.Should().BeTrue();
        _pricing.Verify(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    private sealed class NoopDisposable : IAsyncDisposable
    {
        public static readonly NoopDisposable Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
