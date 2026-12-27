using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderCounts;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrders;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using FluentAssertions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class AdminOrderUnifiedSearchTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData("#3f", "3f", true)]
    [InlineData("#۳F", "3f", true)]
    [InlineData("#3", "3", false)]
    [InlineData("3fa85f64", "3fa85f64", true)]
    [InlineData("cart:3fa85f64", "cart:3fa85f64", true)]
    public void ClassifyDetectsOrderIdQueriesWithPersianDigitsAndTwoCharPrefix(
        string query, string expectedTerm, bool expectedPrefix)
    {
        var classified = OrderSearchNormalization.Classify(query);
        classified.Kind.Should().Be(OrderSearchKind.OrderId);
        classified.NormalizedTerm.Should().Be(expectedTerm);
        classified.AllowOrderPrefixMatch.Should().Be(expectedPrefix);
    }

    [Theory]
    [InlineData("0912", new[] { "0912", "912", "+98912", "98912" })]
    [InlineData("۰۹۱۲-۳۴۵", new[] { "0912345", "912345", "+98912345", "98912345" })]
    [InlineData("+98912", new[] { "+98912", "98912", "0912", "912" })]
    [InlineData("9123456789", new[] { "9123456789", "09123456789", "+989123456789", "989123456789" })]
    public void ClassifyDetectsPhoneQueriesAndBuildsVariants(string query, string[] expectedVariants)
    {
        var classified = OrderSearchNormalization.Classify(query);
        classified.Kind.Should().Be(OrderSearchKind.Phone);
        classified.PhoneVariants.Should().BeEquivalentTo(expectedVariants);
    }

    [Theory]
    [InlineData("علي   كريمي", "علی کریمی")]
    [InlineData("محمد", "محمد")]
    public void ClassifyNormalizesArabicLettersInBuyerName(string query, string expectedNormalized)
    {
        var classified = OrderSearchNormalization.Classify(query);
        classified.Kind.Should().Be(OrderSearchKind.BuyerName);
        classified.NormalizedTerm.Should().Be(expectedNormalized);
    }

    [Fact]
    public void OrderPagingSupportsTwoCharHashPrefixPersianDigitsPhoneAndName()
    {
        var buyerAli = new OrderBuyer(Guid.NewGuid(), "ext-ali", "علی رضایی", "09123456789");
        var buyerKarim = new OrderBuyer(Guid.NewGuid(), "ext-karim", "کریم محمدی", "+989351112233");
        var buyerNullPhone = new OrderBuyer(Guid.NewGuid(), "ext-null", " سارا  ", null);
        var buyers = new Dictionary<Guid, OrderBuyer>
        {
            [buyerAli.Id] = buyerAli,
            [buyerKarim.Id] = buyerKarim,
            [buyerNullPhone.Id] = buyerNullPhone,
        };

        var orderAli = MakeRow(buyerAli.Id, "cart:3fa85f64-0000-0000-0000-000000000001", OrderFinancialStatus.Paid);
        var orderKarim = MakeRow(buyerKarim.Id, "cart:ab120000-0000-0000-0000-000000000002", OrderFinancialStatus.Failed);
        var orderSara = MakeRow(buyerNullPhone.Id, "cart:cd340000-0000-0000-0000-000000000003", OrderFinancialStatus.Processing);
        OrderReadRow[] rows = [orderAli, orderKarim, orderSara];

        // 2-char # prefix with Persian digit
        OrderPaging.Page(rows, new OrderFilter(), search: "#۳F", buyers: buyers)
            .Items.Should().ContainSingle().Which.Details.OrderId.Should().Be(orderAli.Details.OrderId);

        // Legacy orderSearch also supports 2-char # prefix and Persian digits
        OrderPaging.Page(rows, new OrderFilter(), orderSearch: "#۳F")
            .Items.Should().ContainSingle().Which.Details.OrderId.Should().Be(orderAli.Details.OrderId);

        // 1-char # prefix does not match
        OrderPaging.Page(rows, new OrderFilter(), search: "#3", buyers: buyers)
            .Items.Should().BeEmpty();

        // Phone variants
        OrderPaging.Page(rows, new OrderFilter(), search: "+98912", buyers: buyers)
            .Items.Should().ContainSingle().Which.BuyerId.Should().Be(buyerAli.Id);
        OrderPaging.Page(rows, new OrderFilter(), search: "0935", buyers: buyers)
            .Items.Should().ContainSingle().Which.BuyerId.Should().Be(buyerKarim.Id);

        // Arabic/Persian letter normalization + full name
        OrderPaging.Page(rows, new OrderFilter(), search: "علي رضايي", buyers: buyers)
            .Items.Should().ContainSingle().Which.BuyerId.Should().Be(buyerAli.Id);
        OrderPaging.Page(rows, new OrderFilter(), search: "كريم", buyers: buyers)
            .Items.Should().ContainSingle().Which.BuyerId.Should().Be(buyerKarim.Id);
        OrderPaging.Page(rows, new OrderFilter(), search: "سارا", buyers: buyers)
            .Items.Should().ContainSingle().Which.BuyerId.Should().Be(buyerNullPhone.Id);
    }

    [Fact]
    public async Task GetAdminOrdersAndCountsHandlersUseUnifiedSearchAndMatchEachOther()
    {
        var buyerId = new UserId(Guid.NewGuid());
        var buyer = new OrderBuyer(buyerId.Value, "ext-1", "علی رضایی", "09123456789");

        var paidCart = Cart.Create(Guid.NewGuid(), buyerId.Value, buyer.ExternalUserId, ["c1"], null, FinancialScope.TarheElahi);
        paidCart.SetQuote([new CartQuoteItem("c1", "دوره ۱", 100, 0, 0, 100)]);
        paidCart.MarkPaid();
        var paidPurchase = CoursePurchase.Create(
            buyerId,
            ProductSnapshot.Create("c1", "دوره ۱", 100, isFree: false),
            FinancialScope.TarheElahi,
            isFree: false);
        paidPurchase.AttachToCart(paidCart.Id);
        paidPurchase.MarkDebited(Guid.NewGuid());

        var failedCart = Cart.Create(Guid.NewGuid(), buyerId.Value, buyer.ExternalUserId, ["c2"], null, FinancialScope.TarheElahi);
        failedCart.SetQuote([new CartQuoteItem("c2", "دوره ۲", 100, 0, 0, 100)]);
        var failedTopUp = TopUpRequest.CreateGateway(buyerId, 100, 1000, FinancialScope.TarheElahi);
        failedCart.AwaitTopUp(failedTopUp.Id.Value);
        failedTopUp.AttachToCart(failedCart.Id);
        failedTopUp.Reject("خطای تست");

        var pendingCart = Cart.Create(Guid.NewGuid(), buyerId.Value, buyer.ExternalUserId, ["c3"], null, FinancialScope.TarheElahi);
        pendingCart.SetQuote([new CartQuoteItem("c3", "دوره ۳", 100, 0, 0, 100)]);
        var pendingTopUp = TopUpRequest.CreateGateway(buyerId, 100, 1000, FinancialScope.TarheElahi);
        pendingCart.AwaitTopUp(pendingTopUp.Id.Value);
        pendingTopUp.AttachToCart(pendingCart.Id);

        var snapshot = new OrderSnapshot(
            [paidCart, failedCart, pendingCart],
            [failedTopUp, pendingTopUp],
            [paidPurchase],
            [buyer],
            [],
            [],
            [],
            new HashSet<string>(StringComparer.Ordinal));

        var reader = new Mock<IOrderReader>();
        reader.Setup(r => r.ReadAsync(
                null, null, FinancialScope.TarheElahi,
                It.Is<ClassifiedOrderSearch>(c => c.Kind == OrderSearchKind.Phone),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(snapshot);

        var currentUser = new Mock<ICurrentUserService>();
        currentUser.SetupGet(u => u.UserId).Returns(Guid.NewGuid());

        var filter = new AdminOrderFilter(Search: "۰۹۱۲");
        var listResult = await new GetAdminOrdersQueryHandler(reader.Object, currentUser.Object)
            .Handle(new GetAdminOrdersQuery(filter), default);
        var countsResult = await new GetAdminOrderCountsQueryHandler(reader.Object, currentUser.Object)
            .Handle(new GetAdminOrderCountsQuery(filter), default);

        listResult.TotalCount.Should().Be(3);
        countsResult.All.Should().Be(3);
        countsResult.Paid.Should().Be(1);
        countsResult.Pending.Should().Be(1);
        countsResult.Canceled.Should().Be(1);
        countsResult.Action.Should().Be(0);
        countsResult.InTransit.Should().Be(0);
    }

    [Fact]
    public void GatewaySearchMatchesExactReferenceAndKeepsOrderStatusUnchanged()
    {
        var buyer = new UserId(Guid.NewGuid());
        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer", ["c1"], null, FinancialScope.TarheElahi);
        cart.SetQuote([new CartQuoteItem("c1", "Course", 100, 0, 0, 100)]);
        var topUp = TopUpRequest.CreateGateway(buyer, 100, 1000, FinancialScope.TarheElahi);
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.AttachToCart(cart.Id);
        topUp.ConfirmGateway("CaseSensitiveRef", "001234567890", "SEP").IsSuccess.Should().BeTrue();

        var snapshot = new OrderSnapshot([cart], [topUp], [], [new OrderBuyer(buyer.Value, "buyer", "User", null)], [], []);
        var admin = OrderMapping.Build(snapshot, includeAdminResolutionDetails: true);
        var customer = OrderMapping.Build(snapshot);
        admin.Single().Details.FinancialStatus.Should().Be(customer.Single().Details.FinancialStatus);
        customer.Single().GatewayTopUps.Should().BeNull();
        foreach (var query in new[] { topUp.ClientReferenceCode.ToLowerInvariant(), "CaseSensitiveRef", "۰۰۱۲۳۴۵۶۷۸۹۰" })
            OrderPaging.Page(admin, new OrderFilter(), search: query).Items.Should().ContainSingle();
        OrderPaging.Page(admin, new OrderFilter(), search: "casesensitiveref").Items.Should().BeEmpty();
        OrderPaging.Page(admin, new OrderFilter(), search: "001234").Items.Should().BeEmpty();
    }

    [Fact]
    public async Task ValidatorsRejectOverlongSearch()
    {
        var tooLong = new string('a', 101);
        (await new GetAdminOrdersQueryValidator().ValidateAsync(
                new GetAdminOrdersQuery(new AdminOrderFilter(Search: tooLong))))
            .IsValid.Should().BeFalse();

        (await new GetAdminOrderCountsQueryValidator().ValidateAsync(
                new GetAdminOrderCountsQuery(new AdminOrderFilter(Search: tooLong))))
            .IsValid.Should().BeFalse();
    }

    private static OrderReadRow MakeRow(Guid buyerId, string orderId, OrderFinancialStatus financialStatus)
    {
        var details = new OrderDetails(
            OrderId: orderId,
            SourceType: nameof(OrderSourceType.Cart),
            CartId: null,
            CreatedAtUtc: Now,
            UpdatedAtUtc: Now,
            FinancialStatus: financialStatus.ToString(),
            DeliveryStatus: nameof(OrderDeliveryStatus.Pending),
            FinalAmountInNoor: 100,
            ItemCount: 0,
            CartStatus: null,
            ExpiresAtUtc: null,
            CurrentTopUpRequestId: null,
            CartSummary: null,
            Items: [],
            TopUps: [],
            ReservationId: null);
        return new OrderReadRow(buyerId, details);
    }
}
