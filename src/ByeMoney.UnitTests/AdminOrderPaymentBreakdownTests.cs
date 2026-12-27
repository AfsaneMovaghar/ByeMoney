using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrder;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using FluentAssertions;
using Moq;
using static ByeMoney.UnitTests.CheckoutBatchTests;

namespace ByeMoney.UnitTests;

public sealed class AdminOrderPaymentBreakdownTests
{
    private const decimal Rate = 137m;

    private static (Cart Cart, ProvisionedUserWallet Wallet, Account System, OrderBuyer Buyer) CreateReadyCart(
        decimal priceInNoor,
        decimal shippingInNoor = 0m,
        decimal walletRegular = 0m,
        decimal walletGift = 0m,
        string? adminFreeReason = null)
    {
        var buyerId = new UserId(Guid.NewGuid());
        var buyer = new OrderBuyer(buyerId.Value, $"ext-{buyerId.Value:N}", "خریدار آزمون", "09120000000");
        var account = Account.CreateUserAccount(buyerId, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(account.Id, buyerId, FinancialScope.TarheElahi);
        if (walletRegular > 0)
        {
            wallet.ApplyCredit(walletRegular);
        }
        if (walletGift > 0)
        {
            wallet.ApplyGiftCredit(walletGift);
        }

        var system = Account.CreateSystemAccount(FinancialScope.TarheElahi);
        var itemId = "prod-1";
        var cart = adminFreeReason is null
            ? Cart.Create(
                Guid.NewGuid(),
                buyerId.Value,
                buyer.ExternalUserId,
                [new CartItemInput(itemId, ProductItemType.Product, 1)],
                couponCode: null,
                FinancialScope.TarheElahi)
            : Cart.CreateAdminOrder(
                Guid.NewGuid(),
                buyerId.Value,
                buyer.ExternalUserId,
                [new CartItemInput(itemId, ProductItemType.Product, 1)],
                Guid.NewGuid(),
                adminFreeReason,
                FinancialScope.TarheElahi);

        var parcel = new ParcelFacts(200, 10, 10, 5, 100000, false, 1);
        cart.SetQuote(
            [new CartQuoteItem(itemId, "کتاب آزمون", priceInNoor, 0m, 0m, priceInNoor, ProductItemType.Product, Quantity: 1, Parcel: parcel)],
            shippingAmountInNoor: shippingInNoor,
            shippingOriginId: "ramsar",
            shippingOriginLabel: "رامسر");

        return (cart, new ProvisionedUserWallet(account, wallet), system, buyer);
    }

    private static OrderPurchaseLedgerDebit[] ToDebits(IEnumerable<LedgerEntry> entries, Account buyerAccount) =>
        entries
            .Where(e => e.AccountId == buyerAccount.Id && e.ReferenceType == LedgerReferenceType.Purchase && e.Amount < 0 && e.ReferenceId is not null)
            .Select(e => new OrderPurchaseLedgerDebit(e.ReferenceId!, e.BalanceType, -e.Amount))
            .ToArray();

    private static TopUpRequest CreateConfirmedExceptionalTopUp(UserId buyerId, decimal amountNoor, Cart? cart = null, CheckoutBatch? batch = null)
    {
        var topUp = TopUpRequest.CreateGateway(buyerId, amountNoor, Rate, FinancialScope.TarheElahi);
        if (cart is not null)
        {
            topUp.AttachToCart(cart.Id);
        }
        else if (batch is not null)
        {
            batch.AwaitTopUp(batch.QuoteVersion!.Value, topUp);
        }

        topUp.Reject("cancelled");
        var amountRial = topUp.AmountRial!.Value;
        topUp.RecordGatewayResult("evt", "SEP", GatewayResultKinds.Verified, "tx-exc", "rrn-exc", "0", amountRial, amountRial, DateTime.UtcNow);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var evidence = new FinancialReviewEvidence(
            Guid.NewGuid(), 1, today, true,
            DepositReference: "deposit-exc", DepositDate: today, DepositAmountRial: amountRial,
            Note: "Exceptional confirmation", ManualRefundReference: null);
        topUp.ResolveManualReview(
            topUp.ReviewCaseId!, FinancialReviewOutcomeCodes.ConfirmedExceptional, "deposit-exc",
            evidence, Guid.NewGuid(), "Admin").IsSuccess.Should().BeTrue();
        topUp.IsExceptionalConfirmation.Should().BeTrue();
        return topUp;
    }

    private static async Task<AdminOrderDetails> HandleAsync(
        OrderSnapshot snapshot,
        string orderId,
        IReadOnlyList<OrderPurchaseLedgerDebit> debits,
        Action<Mock<IOrderReader>>? verifyReader = null)
    {
        var reader = new Mock<IOrderReader>();
        reader.Setup(r => r.ReadAsync(null, null, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(snapshot);
        reader.Setup(r => r.ReadPurchaseLedgerDebitsAsync(
                FinancialScope.TarheElahi,
                It.IsAny<Guid>(),
                It.IsAny<IReadOnlyCollection<string>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(debits);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.SetupGet(c => c.UserId).Returns(Guid.NewGuid());

        var handler = new GetAdminOrderQueryHandler(reader.Object, currentUser.Object);
        var result = await handler.Handle(new GetAdminOrderQuery(orderId), CancellationToken.None);
        verifyReader?.Invoke(reader);
        return result;
    }

    [Fact]
    public async Task WalletOnlyPaidOrderIncludesGiftAndRegularAcrossItemsAndShipping()
    {
        var (cart, wallet, system, buyer) = CreateReadyCart(priceInNoor: 200m, shippingInNoor: 50m, walletRegular: 180m, walletGift: 100m);
        var records = CartPayment.Apply(cart, wallet, system, Rate);
        var snapshot = new OrderSnapshot([cart], [], records.Purchases, [buyer], records.PhysicalPurchases, []);
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);
        var debits = ToDebits(records.LedgerEntries, wallet.Account);

        var result = await HandleAsync(snapshot, orderId, debits);

        result.PaymentBreakdown.Should().NotBeNull();
        var breakdown = result.PaymentBreakdown!;
        breakdown.GiftAmountInNoor.Should().Be(100m);
        breakdown.RegularAmountInNoor.Should().Be(150m);
        breakdown.IsSharedGatewayTopUp.Should().BeFalse();
        breakdown.GatewayTopUpAppliedInNoor.Should().Be(0m);
        breakdown.GatewayTopUpTotalInNoor.Should().BeNull();
        breakdown.GatewayTopUpAmountRial.Should().BeNull();
        breakdown.PreviousWalletRegularInNoor.Should().Be(150m);
        breakdown.BatchTotalInNoor.Should().BeNull();
        breakdown.BatchGiftInNoor.Should().BeNull();
        breakdown.BatchRegularInNoor.Should().BeNull();
        breakdown.BatchGatewayTopUpAppliedInNoor.Should().BeNull();
        breakdown.BatchGatewayTopUpTotalInNoor.Should().BeNull();
        breakdown.BatchGatewayTopUpAmountRial.Should().BeNull();
        breakdown.BatchPreviousWalletRegularInNoor.Should().BeNull();
    }

    [Fact]
    public async Task SingleOrderWithLinkedConfirmedGatewayTopUpSplitsGiftPreviousAndGateway()
    {
        var (cart, wallet, system, buyer) = CreateReadyCart(priceInNoor: 400m, shippingInNoor: 50m, walletRegular: 150m, walletGift: 100m);
        var topUp = TopUpRequest.CreateGateway(wallet.Wallet.UserId, 200m, Rate, FinancialScope.TarheElahi);
        topUp.AttachToCart(cart.Id);
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.ConfirmGateway("ref-1", "111222333444", "SEP").IsSuccess.Should().BeTrue();
        wallet.Wallet.ApplyCredit(200m);

        var records = CartPayment.Apply(cart, wallet, system, Rate);
        var snapshot = new OrderSnapshot([cart], [topUp], records.Purchases, [buyer], records.PhysicalPurchases, []);
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);
        var debits = ToDebits(records.LedgerEntries, wallet.Account);

        var result = await HandleAsync(snapshot, orderId, debits);

        var breakdown = result.PaymentBreakdown!;
        breakdown.Should().NotBeNull();
        breakdown.GiftAmountInNoor.Should().Be(100m);
        breakdown.RegularAmountInNoor.Should().Be(350m);
        breakdown.IsSharedGatewayTopUp.Should().BeFalse();
        breakdown.GatewayTopUpAppliedInNoor.Should().Be(200m);
        breakdown.GatewayTopUpTotalInNoor.Should().Be(200m);
        breakdown.GatewayTopUpAmountRial.Should().Be(200m * Rate);
        breakdown.PreviousWalletRegularInNoor.Should().Be(150m);
        breakdown.BatchTotalInNoor.Should().BeNull();
    }

    [Fact]
    public async Task RoundingSurplusClampsAppliedGatewayTopUpAndKeepsTotalAndRial()
    {
        // Order: 100 total (60 gift + 40 regular), linked gateway top-up: 41 noor (surplus of 1 noor)
        var (cart, wallet, system, buyer) = CreateReadyCart(priceInNoor: 100m, shippingInNoor: 0m, walletRegular: 0m, walletGift: 60m);
        var topUp = TopUpRequest.CreateGateway(wallet.Wallet.UserId, 41m, Rate, FinancialScope.TarheElahi);
        topUp.AttachToCart(cart.Id);
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.ConfirmGateway("ref-surplus", "999888777666", "SEP").IsSuccess.Should().BeTrue();
        wallet.Wallet.ApplyCredit(41m);

        var records = CartPayment.Apply(cart, wallet, system, Rate);
        var snapshot = new OrderSnapshot([cart], [topUp], records.Purchases, [buyer], records.PhysicalPurchases, []);
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);
        var debits = ToDebits(records.LedgerEntries, wallet.Account);

        var result = await HandleAsync(snapshot, orderId, debits);

        var breakdown = result.PaymentBreakdown!;
        breakdown.GiftAmountInNoor.Should().Be(60m);
        breakdown.RegularAmountInNoor.Should().Be(40m);
        breakdown.IsSharedGatewayTopUp.Should().BeFalse();
        breakdown.GatewayTopUpAppliedInNoor.Should().Be(40m);
        breakdown.GatewayTopUpTotalInNoor.Should().Be(41m);
        breakdown.GatewayTopUpAmountRial.Should().Be(41m * Rate);
        breakdown.PreviousWalletRegularInNoor.Should().Be(0m);
    }

    [Fact]
    public async Task UnlinkedLateConfirmedAndExceptionalTopUpsAreIgnored()
    {
        // Case A: cart has an abandoned/late-confirmed topUp attached to cartId, plus a separate wallet payment (cart.TopUpRequestId points to active pending or rejected? Here a newer confirmed one vs old late-confirmed)
        var (cartA, walletA, systemA, buyerA) = CreateReadyCart(priceInNoor: 200m, shippingInNoor: 0m, walletRegular: 200m, walletGift: 0m);
        var abandonedLateConfirmed = TopUpRequest.CreateGateway(walletA.Wallet.UserId, 150m, Rate, FinancialScope.TarheElahi);
        abandonedLateConfirmed.AttachToCart(cartA.Id);
        abandonedLateConfirmed.ConfirmGateway("late-ref", "101010101010", "SEP").IsSuccess.Should().BeTrue();

        var unrelatedConfirmed = TopUpRequest.CreateGateway(walletA.Wallet.UserId, 180m, Rate, FinancialScope.TarheElahi);
        unrelatedConfirmed.ConfirmGateway("other-ref", "202020202020", "SEP").IsSuccess.Should().BeTrue();

        // cartA.TopUpRequestId is null (paid from wallet directly)
        var recordsA = CartPayment.Apply(cartA, walletA, systemA, Rate);
        var snapshotA = new OrderSnapshot([cartA], [abandonedLateConfirmed, unrelatedConfirmed], recordsA.Purchases, [buyerA], recordsA.PhysicalPurchases, []);
        var resultA = await HandleAsync(
            snapshotA,
            OrderIdFormat.For(OrderSourceType.Cart, cartA.Id),
            ToDebits(recordsA.LedgerEntries, walletA.Account));

        resultA.PaymentBreakdown!.GatewayTopUpAppliedInNoor.Should().Be(0m);
        resultA.PaymentBreakdown.GatewayTopUpTotalInNoor.Should().BeNull();
        resultA.PaymentBreakdown.GatewayTopUpAmountRial.Should().BeNull();
        resultA.PaymentBreakdown.PreviousWalletRegularInNoor.Should().Be(200m);

        // Case B: cart.TopUpRequestId points to a Confirmed exceptional top-up -> must be ignored
        var (cartB, walletB, systemB, buyerB) = CreateReadyCart(priceInNoor: 200m, shippingInNoor: 0m, walletRegular: 200m, walletGift: 0m);
        var exceptional = CreateConfirmedExceptionalTopUp(walletB.Wallet.UserId, 120m, cart: cartB);
        cartB.AwaitTopUp(exceptional.Id.Value);

        var recordsB = CartPayment.Apply(cartB, walletB, systemB, Rate);
        var snapshotB = new OrderSnapshot([cartB], [exceptional], recordsB.Purchases, [buyerB], recordsB.PhysicalPurchases, []);
        var resultB = await HandleAsync(
            snapshotB,
            OrderIdFormat.For(OrderSourceType.Cart, cartB.Id),
            ToDebits(recordsB.LedgerEntries, walletB.Account));

        resultB.PaymentBreakdown!.GatewayTopUpAppliedInNoor.Should().Be(0m);
        resultB.PaymentBreakdown.GatewayTopUpTotalInNoor.Should().BeNull();
        resultB.PaymentBreakdown.GatewayTopUpAmountRial.Should().BeNull();
        resultB.PaymentBreakdown.PreviousWalletRegularInNoor.Should().Be(200m);

        // Case C: cart.TopUpRequestId points to a newer rejected top-up while an older attempt on the same cart was late-confirmed
        var (cartC, walletC, systemC, buyerC) = CreateReadyCart(priceInNoor: 200m, shippingInNoor: 0m, walletRegular: 200m, walletGift: 0m);
        var oldLateConfirmed = TopUpRequest.CreateGateway(walletC.Wallet.UserId, 150m, Rate, FinancialScope.TarheElahi);
        oldLateConfirmed.AttachToCart(cartC.Id);
        oldLateConfirmed.ConfirmGateway("old-late", "303030303030", "SEP").IsSuccess.Should().BeTrue();
        var currentUnconfirmed = TopUpRequest.CreateGateway(walletC.Wallet.UserId, 150m, Rate, FinancialScope.TarheElahi);
        currentUnconfirmed.AttachToCart(cartC.Id);
        cartC.AwaitTopUp(currentUnconfirmed.Id.Value);

        var recordsC = CartPayment.Apply(cartC, walletC, systemC, Rate);
        var snapshotC = new OrderSnapshot([cartC], [oldLateConfirmed, currentUnconfirmed], recordsC.Purchases, [buyerC], recordsC.PhysicalPurchases, []);
        var resultC = await HandleAsync(
            snapshotC,
            OrderIdFormat.For(OrderSourceType.Cart, cartC.Id),
            ToDebits(recordsC.LedgerEntries, walletC.Account));

        resultC.PaymentBreakdown!.GatewayTopUpAppliedInNoor.Should().Be(0m);
        resultC.PaymentBreakdown.GatewayTopUpTotalInNoor.Should().BeNull();
        resultC.PaymentBreakdown.PreviousWalletRegularInNoor.Should().Be(200m);
    }

    [Fact]
    public async Task CheckoutBatchWithSharedConfirmedGatewayTopUpReportsChildAndBatchBreakdown()
    {
        var batch = NewBatch();
        SetQuote(batch); // total = 265 noor across 3 child carts
        var account = Account.CreateUserAccount(batch.BuyerId, batch.ScopeId);
        var wallet = Wallet.Create(account.Id, batch.BuyerId, batch.ScopeId);
        wallet.ApplyGiftCredit(60m);
        wallet.ApplyCredit(100m);
        var funds = new BatchFunds(new(account, wallet), Account.CreateSystemAccount(batch.ScopeId), Rate, true);

        var topUp = BatchSettlement.Apply(batch, null, funds).Charge!; // deficit = 265 - 160 = 105
        topUp.ConfirmGateway("batch-ref", "555666777888", "SEP").IsSuccess.Should().BeTrue();
        wallet.ApplyCredit(105m);
        BatchSettlement.Apply(batch, topUp, funds);
        var payments = BatchSettlement.Apply(batch, topUp, funds).Payments!;

        var allCarts = payments.Select(p => p.Order!).ToArray();
        var allPurchases = payments.SelectMany(p => p.Purchases).ToArray();
        var allPhysical = payments.SelectMany(p => p.PhysicalPurchases).ToArray();
        var buyer = new OrderBuyer(batch.BuyerId.Value, batch.BuyerExternalUserId, "خریدار بسته", null);
        var snapshot = new OrderSnapshot(allCarts, [topUp], allPurchases, [buyer], allPhysical, []);
        var allDebits = ToDebits(payments.SelectMany(p => p.LedgerEntries), account);

        var childPayment = payments.First();
        var childCart = childPayment.Order!;
        var childDebits = ToDebits(childPayment.LedgerEntries, account);
        var expectedChildGift = childDebits.Where(d => d.BalanceType == LedgerBalanceType.Gift).Sum(d => d.AmountInNoor);
        var expectedChildRegular = childDebits.Where(d => d.BalanceType == LedgerBalanceType.Regular).Sum(d => d.AmountInNoor);

        var result = await HandleAsync(snapshot, OrderIdFormat.For(OrderSourceType.Cart, childCart.Id), allDebits);

        var breakdown = result.PaymentBreakdown!;
        breakdown.Should().NotBeNull();
        breakdown.IsSharedGatewayTopUp.Should().BeTrue();
        breakdown.GiftAmountInNoor.Should().Be(expectedChildGift);
        breakdown.RegularAmountInNoor.Should().Be(expectedChildRegular);
        breakdown.GatewayTopUpAppliedInNoor.Should().BeNull();
        breakdown.GatewayTopUpTotalInNoor.Should().BeNull();
        breakdown.GatewayTopUpAmountRial.Should().BeNull();
        breakdown.PreviousWalletRegularInNoor.Should().BeNull();

        breakdown.BatchTotalInNoor.Should().Be(265m);
        breakdown.BatchGiftInNoor.Should().Be(60m);
        breakdown.BatchRegularInNoor.Should().Be(205m);
        breakdown.BatchGatewayTopUpAppliedInNoor.Should().Be(105m);
        breakdown.BatchGatewayTopUpTotalInNoor.Should().Be(105m);
        breakdown.BatchGatewayTopUpAmountRial.Should().Be(105m * Rate);
        breakdown.BatchPreviousWalletRegularInNoor.Should().Be(100m);
    }

    [Fact]
    public async Task CheckoutBatchExceptionalTopUpIsIgnored()
    {
        var batch = NewBatch();
        SetQuote(batch);
        var account = Account.CreateUserAccount(batch.BuyerId, batch.ScopeId);
        var wallet = Wallet.Create(account.Id, batch.BuyerId, batch.ScopeId);
        wallet.ApplyCredit(265m);
        var system = Account.CreateSystemAccount(batch.ScopeId);
        batch.BeginFinalizing(batch.QuoteVersion!.Value);
        var records = CartPayment.ApplyBatch(batch, batch.QuoteVersion!.Value, new(account, wallet), system, Rate);

        var allCarts = records.Select(r => r.Order!).ToArray();
        var matchingExceptional = CreateConfirmedExceptionalTopUp(batch.BuyerId, 105m);
        typeof(TopUpRequest).GetProperty(nameof(TopUpRequest.CheckoutBatchId))!
            .SetValue(matchingExceptional, batch.Id);

        var buyer = new OrderBuyer(batch.BuyerId.Value, batch.BuyerExternalUserId, "خریدار بسته", null);
        var snapshot = new OrderSnapshot(
            allCarts,
            [matchingExceptional],
            records.SelectMany(r => r.Purchases).ToArray(),
            [buyer],
            records.SelectMany(r => r.PhysicalPurchases).ToArray(),
            []);
        var allDebits = ToDebits(records.SelectMany(r => r.LedgerEntries), account);

        var firstChild = records[0].Order!;
        var firstChildDebits = ToDebits(records[0].LedgerEntries, account);
        var result = await HandleAsync(
            snapshot,
            OrderIdFormat.For(OrderSourceType.Cart, firstChild.Id),
            allDebits);

        var breakdown = result.PaymentBreakdown!;
        breakdown.IsSharedGatewayTopUp.Should().BeFalse();
        breakdown.GiftAmountInNoor.Should().Be(firstChildDebits.Where(d => d.BalanceType == LedgerBalanceType.Gift).Sum(d => d.AmountInNoor));
        breakdown.RegularAmountInNoor.Should().Be(firstChildDebits.Where(d => d.BalanceType == LedgerBalanceType.Regular).Sum(d => d.AmountInNoor));
        breakdown.GatewayTopUpAppliedInNoor.Should().Be(0m);
        breakdown.GatewayTopUpTotalInNoor.Should().BeNull();
        breakdown.BatchTotalInNoor.Should().BeNull();
    }

    [Fact]
    public async Task UnpaidOrderReturnsNullPaymentBreakdownAndSkipsLedgerRead()
    {
        var (cart, wallet, _, buyer) = CreateReadyCart(priceInNoor: 200m, shippingInNoor: 50m);
        var topUp = TopUpRequest.CreateGateway(wallet.Wallet.UserId, 250m, Rate, FinancialScope.TarheElahi);
        topUp.AttachToCart(cart.Id);
        cart.AwaitTopUp(topUp.Id.Value);

        var snapshot = new OrderSnapshot([cart], [topUp], [], [buyer], [], []);
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);

        var result = await HandleAsync(
            snapshot,
            orderId,
            [],
            reader => reader.Verify(
                r => r.ReadPurchaseLedgerDebitsAsync(
                    It.IsAny<string>(),
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()),
                Times.Never));

        result.PaymentBreakdown.Should().BeNull();
    }

    [Fact]
    public async Task FreeOrderReturnsNullPaymentBreakdownAndSkipsLedgerRead()
    {
        var (cart, wallet, system, buyer) = CreateReadyCart(
            priceInNoor: 200m,
            shippingInNoor: 30m,
            adminFreeReason: "هدیهٔ ویژه");
        var records = CartPayment.Apply(cart, wallet, system, Rate);
        var snapshot = new OrderSnapshot([cart], [], records.Purchases, [buyer], records.PhysicalPurchases, []);
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);

        var result = await HandleAsync(
            snapshot,
            orderId,
            [],
            reader => reader.Verify(
                r => r.ReadPurchaseLedgerDebitsAsync(
                    It.IsAny<string>(),
                    It.IsAny<Guid>(),
                    It.IsAny<IReadOnlyCollection<string>>(),
                    It.IsAny<CancellationToken>()),
                Times.Never));

        result.Order.FinalAmountInNoor.Should().Be(0m);
        result.PaymentBreakdown.Should().BeNull();
    }

    [Fact]
    public async Task LegacyOrderWithoutPurchaseLedgerEntriesReturnsNullPaymentBreakdown()
    {
        var (cart, wallet, system, buyer) = CreateReadyCart(priceInNoor: 200m, shippingInNoor: 50m, walletRegular: 250m);
        var records = CartPayment.Apply(cart, wallet, system, Rate);
        var snapshot = new OrderSnapshot([cart], [], records.Purchases, [buyer], records.PhysicalPurchases, []);
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);

        var result = await HandleAsync(snapshot, orderId, debits: []);

        result.PaymentBreakdown.Should().BeNull();
    }

    [Fact]
    public async Task TopUpCheckoutOrderUsesSourceTopUpRequestAndPurchaseLedgerDebits()
    {
        var buyerId = new UserId(Guid.NewGuid());
        var buyer = new OrderBuyer(buyerId.Value, $"ext-{buyerId.Value:N}", "خریدار دوره", null);
        var topUp = TopUpRequest.CreateGateway(
            buyerId,
            120m,
            Rate,
            FinancialScope.TarheElahi,
            [new PendingItemSnapshot(PendingItemType.Course, "course-1", 200m)]);
        topUp.ConfirmGateway("direct-ref", "777888999000", "SEP").IsSuccess.Should().BeTrue();

        var input = System.Text.Encoding.UTF8.GetBytes($"{topUp.Id.Value:N}:course-1");
        var purchaseId = new CoursePurchaseId(new Guid(System.Security.Cryptography.SHA256.HashData(input).AsSpan(0, 16)));
        var purchase = CoursePurchase.Create(
            buyerId,
            ProductSnapshot.Create("course-1", "دورهٔ تست", 200m, referenceRialPerNoorAtPurchaseTime: Rate),
            FinancialScope.TarheElahi,
            purchaseId: purchaseId);
        purchase.MarkDebited(Guid.NewGuid());
        purchase.RecordPaymentShares(new PaymentShares(150m, 50m));

        var snapshot = new OrderSnapshot([], [topUp], [purchase], [buyer], [], []);
        var orderId = OrderIdFormat.For(OrderSourceType.TopUpCheckout, topUp.Id.Value);
        OrderPurchaseLedgerDebit[] debits =
        [
            new(purchase.Id.Value.ToString(), LedgerBalanceType.Gift, 50m),
            new(purchase.Id.Value.ToString(), LedgerBalanceType.Regular, 150m),
        ];

        var result = await HandleAsync(snapshot, orderId, debits);

        var breakdown = result.PaymentBreakdown!;
        breakdown.Should().NotBeNull();
        breakdown.GiftAmountInNoor.Should().Be(50m);
        breakdown.RegularAmountInNoor.Should().Be(150m);
        breakdown.IsSharedGatewayTopUp.Should().BeFalse();
        breakdown.GatewayTopUpAppliedInNoor.Should().Be(120m);
        breakdown.GatewayTopUpTotalInNoor.Should().Be(120m);
        breakdown.GatewayTopUpAmountRial.Should().Be(120m * Rate);
        breakdown.PreviousWalletRegularInNoor.Should().Be(30m);
    }
}
