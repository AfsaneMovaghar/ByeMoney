using ByeMoney.API.Contracts.Carts;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Interfaces;
using ByeMoney.Application.Modules.Purchases.Queries.GetActiveCart;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Settings;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class CartReferenceRateHandlingTests
{
    private const string PublicUnavailableMessage = "سرویس خرید موقتاً در دسترس نیست.";

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("invalid")]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("1000000000000000000")]
    public async Task PurchaseAsync_WithMissingOrInvalidRate_ReturnsUnavailableBeforeCallingStrapiCheck(string? rawRate)
    {
        var harness = new Harness(rawRate);
        var cart = harness.AddReadyCart(100m);

        var result = await harness.Service.PurchaseAsync(harness.Buyer.Id.Value, cart.Id, default);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        result.ErrorMessage.Should().Be(PublicUnavailableMessage);
        cart.Status.Should().Be(CartStatus.Ready);
        harness.Pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Never);
        harness.Store.Verify(x => x.PayAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()), Times.Never);
        harness.Store.Verify(x => x.FailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.Logger.Verify(
            x => x.Log(
                LogLevel.Error,
                It.IsAny<EventId>(),
                It.Is<It.IsAnyType>((v, _) => v.ToString()!.Contains(SystemSettingConstants.Keys.RialToNoor)),
                null,
                It.IsAny<Func<It.IsAnyType, Exception?, string>>()),
            Times.Once);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("invalid")]
    [InlineData("0")]
    [InlineData("-5")]
    [InlineData("12.34")]
    public async Task ResponseAsync_WithShortfallAndInvalidRate_ReturnsStructuredUnavailableWithoutException(string? rawRate)
    {
        var harness = new Harness(rawRate);
        var cart = harness.AddReadyCart(100m);

        var getResult = await harness.Service.GetAsync(harness.Buyer.Id.Value, cart.Id, default);
        var activeResult = await harness.Service.GetActiveAsync(harness.Buyer.Id.Value, default);

        getResult.IsFailure.Should().BeTrue();
        getResult.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        getResult.ErrorMessage.Should().Be(PublicUnavailableMessage);

        activeResult.IsFailure.Should().BeTrue();
        activeResult.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        activeResult.ErrorMessage.Should().Be(PublicUnavailableMessage);

        cart.Status.Should().Be(CartStatus.Ready);
        harness.Store.Verify(x => x.FailAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ReadOnlyResponsesWithoutShortfall_SucceedEvenWhenRateIsInvalid()
    {
        var harness = new Harness("invalid", walletBalance: 200m);
        var sufficientReady = harness.AddReadyCart(100m);
        var awaiting = harness.AddReadyCart(100m);
        awaiting.AwaitTopUp(Guid.NewGuid());
        var paid = harness.AddReadyCart(100m);
        paid.MarkPaid();

        (await harness.Service.GetAsync(harness.Buyer.Id.Value, sufficientReady.Id, default)).IsSuccess.Should().BeTrue();
        (await harness.Service.GetAsync(harness.Buyer.Id.Value, awaiting.Id, default)).IsSuccess.Should().BeTrue();
        (await harness.Service.GetAsync(harness.Buyer.Id.Value, paid.Id, default)).IsSuccess.Should().BeTrue();
        (await harness.Service.PurchaseAsync(harness.Buyer.Id.Value, paid.Id, default)).IsSuccess.Should().BeTrue();

        harness.Settings.Verify(x => x.GetValueByKeyAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        harness.Pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ConfirmedTopUpWithInvalidRate_PreservesAwaitingTopUpAndCompletesOnceRateIsFixed()
    {
        var harness = new Harness("invalid", walletBalance: 100m);
        var cart = harness.AddReadyCart(100m);
        var topUp = TopUpRequest.CreateGateway(harness.Buyer.Id, 100m, 137m, FinancialScope.TarheElahi);
        topUp.AttachToCart(cart.Id);
        topUp.ConfirmGateway("tx-1", "rrn-1", "SEP").IsSuccess.Should().BeTrue();
        cart.AwaitTopUp(topUp.Id.Value);
        harness.TopUps.Setup(x => x.GetByIdAsync(topUp.Id, It.IsAny<CancellationToken>())).ReturnsAsync(topUp);

        var blocked = await harness.Service.PurchaseAsync(harness.Buyer.Id.Value, cart.Id, default);
        blocked.IsFailure.Should().BeTrue();
        blocked.ErrorCode.Should().Be(CartErrorCodes.Unavailable);
        cart.Status.Should().Be(CartStatus.AwaitingTopUp);
        harness.Pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Never);
        harness.Store.Verify(x => x.PayAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>(), It.IsAny<decimal?>()), Times.Never);
        harness.Store.Verify(x => x.CreateTopUpAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);

        harness.SetRawRate("137");
        harness.Store.Setup(x => x.PayAsync(cart.Id, harness.Buyer.Id.Value, cart.ReservationId, It.IsAny<CancellationToken>(), 137m))
            .Callback(() => cart.MarkPaid())
            .ReturnsAsync(Result<Cart>.Success(cart));

        var recovered = await harness.Service.PurchaseAsync(harness.Buyer.Id.Value, cart.Id, default);
        recovered.IsSuccess.Should().BeTrue();
        recovered.Value.Status.Should().Be(nameof(CartStatus.Paid));
        harness.Pricing.Verify(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), "check", It.IsAny<CancellationToken>()), Times.Once);
        harness.Store.Verify(x => x.PayAsync(cart.Id, harness.Buyer.Id.Value, cart.ReservationId, It.IsAny<CancellationToken>(), 137m), Times.Once);
    }

    [Fact]
    public void CartHttpResults_MapsUnavailableToHttp503WithPublicMessage()
    {
        var failure = Result<CartResponse>.Failure(CartErrors.PurchaseUnavailable, CartErrorCodes.Unavailable);

        var result = CartHttpResults.From(failure).Should().BeOfType<ObjectResult>().Subject;

        result.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var body = result.Value.Should().BeOfType<CartErrorResponse>().Subject;
        body.Code.Should().Be("CART_UNAVAILABLE");
        body.Error.Should().Be(PublicUnavailableMessage);
    }

    [Fact]
    public async Task CartsController_GetActive_MapsUnavailableResultToHttp503()
    {
        var sender = new Mock<ISender>();
        sender.Setup(x => x.Send(It.IsAny<GetActiveCartQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result<CartResponse?>.Failure(CartErrors.PurchaseUnavailable, CartErrorCodes.Unavailable));
        var controller = new CartsController(sender.Object);

        var actionResult = await controller.GetActive(default);

        var objectResult = actionResult.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);
        var body = objectResult.Value.Should().BeOfType<CartErrorResponse>().Subject;
        body.Code.Should().Be("CART_UNAVAILABLE");
        body.Error.Should().Be(PublicUnavailableMessage);
    }

    private sealed class Harness
    {
        private string? _rawRate;

        public Harness(string? rawRate, decimal walletBalance = 0m)
        {
            _rawRate = rawRate;
            Buyer = User.CreateInitial("rate-test-buyer");
            Users.Setup(x => x.GetByIdAsync(Buyer.Id, It.IsAny<CancellationToken>())).ReturnsAsync(Buyer);
            Settings.Setup(x => x.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => _rawRate);
            Pricing.Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(Result.Success());

            if (walletBalance > 0m)
            {
                var wallet = Wallet.Create(new AccountId(Guid.NewGuid()), Buyer.Id, FinancialScope.TarheElahi);
                wallet.ApplyCredit(walletBalance);
                Wallets.Setup(x => x.GetByUserIdAsync(Buyer.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
                    .ReturnsAsync(wallet);
            }

            Service = new CartService(
                Store.Object,
                Pricing.Object,
                Users.Object,
                Wallets.Object,
                Settings.Object,
                Purchases.Object,
                TopUps.Object,
                logger: Logger.Object);
        }

        public User Buyer { get; }
        public Mock<ICartStore> Store { get; } = new();
        public Mock<ICartPricingClient> Pricing { get; } = new();
        public Mock<IUserRepository> Users { get; } = new();
        public Mock<IWalletRepository> Wallets { get; } = new();
        public Mock<ISystemSettingRepository> Settings { get; } = new();
        public Mock<ICoursePurchaseRepository> Purchases { get; } = new();
        public Mock<ITopUpRequestRepository> TopUps { get; } = new();
        public Mock<ILogger<CartService>> Logger { get; } = new();
        public CartService Service { get; }

        public void SetRawRate(string? rawRate) => _rawRate = rawRate;

        public Cart AddReadyCart(decimal priceInNoor)
        {
            var cart = Cart.Create(Guid.NewGuid(), Buyer.Id.Value, Buyer.ExternalUserId, ["course-" + Guid.NewGuid().ToString("N")], null, FinancialScope.TarheElahi);
            cart.SetQuote([new(cart.RequestedItemSignatures[0], "دوره", priceInNoor, 0m, 0m, priceInNoor)]);
            Store.Setup(x => x.FindAsync(cart.Id, Buyer.Id.Value, It.IsAny<CancellationToken>())).ReturnsAsync(cart);
            Store.Setup(x => x.FindActiveAsync(Buyer.Id.Value, FinancialScope.TarheElahi, It.IsAny<CancellationToken>())).ReturnsAsync(cart);
            return cart;
        }
    }
}
