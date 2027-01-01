using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrder;
using ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrders;
using ByeMoney.Application.Modules.Purchases.Queries.GetMyOrder;
using ByeMoney.Application.Modules.Purchases.Queries.GetMyOrders;
using System.Security.Cryptography;
using System.Text;
using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using FluentAssertions;
using Moq;
using ByeMoney.API.Controllers;
using ByeMoney.Domain.Modules.Identity.Constants;
using Microsoft.AspNetCore.Authorization;
using System.Reflection;

namespace ByeMoney.UnitTests;

public sealed class OrderTests
{
    private readonly User _buyer = User.CreateInitial("tracking-buyer");

    [Fact]
    public void PreparingCartHasUnknownAmountsAndNoInventedPurchases()
    {
        var cart = CreateCart("a", "b");
        var order = Map([cart]).Single().Details;
        order.FinancialStatus.Should().Be("Preparing");
        order.FinalAmountInNoor.Should().BeNull();
        order.ItemCount.Should().Be(2);
        order.Items.Should().OnlyContain(item => item.PurchaseId == null && item.Title == null &&
            item.FinalAmountInNoor == null && item.TransactionId == null);
        order.TopUps.Should().BeEmpty();
    }

    [Fact]
    public void CartGroupsMultiplePurchasesAndKeepsSnapshotPricesAndPartialDelivery()
    {
        var cart = QuotedCart();
        cart.MarkPaid();
        var first = Purchase("a", 0, cart);
        first.MarkNotificationSent();
        var second = Purchase("b", 30, cart);
        second.RecordNotificationFailure("خطای آزمایشی تحویل");
        var rows = Map([cart], purchases: [first, second]);
        rows.Should().ContainSingle();
        var order = rows.Single().Details;
        order.FinancialStatus.Should().Be("Paid");
        order.DeliveryStatus.Should().Be("PartiallyDelivered");
        order.FinalAmountInNoor.Should().Be(30);
        order.Items[0].PriceInNoor.Should().Be(100);
        order.Items[0].FinalAmountInNoor.Should().Be(0);
        order.Items[1].FinancialStatus.Should().Be("Paid");
        order.Items[1].DeliveryStatus.Should().Be("Pending");
        order.Items[1].Title.Should().Be("عنوان خرید b");
        second.MarkNotificationSent();
        Map([cart], purchases: [first, second]).Single().Details.DeliveryStatus.Should().Be("Delivered");
    }

    [Fact]
    public void ConfirmedTopUpDoesNotMeanSuccessfulPurchaseAndReopenKeepsIdentityAndAllTopUps()
    {
        var cart = QuotedCart();
        var old = TopUp();
        old.Confirm("confirmed-topup");
        cart.AwaitTopUp(old.Id.Value);
        old.AttachToCart(cart.Id);
        Map([cart], [old]).Single().Details.FinancialStatus.Should().Be("Processing");
        cart.Fail();
        var failed = Map([cart], [old]).Single().Details;
        failed.FinancialStatus.Should().Be("Failed");
        failed.DeliveryStatus.Should().Be("NotStarted");
        cart.RecordSynchronization(true, null);
        cart.Reopen();
        Quote(cart);
        var current = TopUp();
        cart.AwaitTopUp(current.Id.Value);
        current.AttachToCart(cart.Id);
        var reopened = Map([cart], [old, current]).Single().Details;
        reopened.OrderId.Should().Be(failed.OrderId);
        reopened.TopUps.Should().HaveCount(2);
        reopened.CurrentTopUpRequestId.Should().Be(current.Id.Value);
        reopened.FinancialStatus.Should().Be("AwaitingPayment");
    }

    [Theory]
    [InlineData(GatewayResultKinds.Unknown)]
    [InlineData(GatewayResultKinds.ReverseFailed)]
    public void AmbiguousCurrentPaymentRequiresReview(string kind)
    {
        var cart = QuotedCart();
        var topUp = TopUp();
        Set(topUp, nameof(TopUpRequest.GatewayResultKind), kind);
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.AttachToCart(cart.Id);
        cart.Fail();
        Map([cart], [topUp]).Single().Details.FinancialStatus.Should().Be("RequiresReview");
    }

    [Fact]
    public void OpenReviewAndForeignLinksRequireReviewWithoutLeakingOtherBuyersData()
    {
        var cart = QuotedCart();
        var topUp = TopUp();
        topUp.OpenFinancialReview("case", "reason");
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.AttachToCart(cart.Id);
        Map([cart], [topUp]).Single().Details.FinancialStatus.Should().Be("RequiresReview");
        Set(topUp, nameof(TopUpRequest.UserId), UserId.New());
        var order = Map([cart], [topUp]).Single().Details;
        order.FinancialStatus.Should().Be("RequiresReview");
        order.TopUps.Should().BeEmpty();
    }

    [Fact]
    public void PaidCartMustHaveCompletePurchasesAndNonPaidCartCannotHideCommittedPurchase()
    {
        var cart = QuotedCart();
        var purchase = Purchase("a", 0, cart);
        Map([cart], purchases: [purchase]).Single().Details.FinancialStatus.Should().Be("RequiresReview");
        cart.MarkPaid();
        Map([cart]).Single().Details.FinancialStatus.Should().Be("RequiresReview");
        Map([cart], purchases: [purchase]).Single().Details.FinancialStatus.Should().Be("RequiresReview");
    }

    [Fact]
    public void PreviousFailedTopUpCannotUndoPaidCart()
    {
        var cart = QuotedCart();
        var topUp = TopUp();
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.AttachToCart(cart.Id);
        topUp.Reject("رد آزمایشی");
        cart.Fail();
        cart.RecordSynchronization(true, null);
        cart.Reopen();
        Quote(cart);
        cart.MarkPaid();
        var order = Map([cart], [topUp], [Purchase("a", 0, cart), Purchase("b", 30, cart)]).Single().Details;
        order.FinancialStatus.Should().Be("Paid");
        order.TopUps.Single().Status.Should().Be("Rejected");
    }

    [Fact]
    public void ReservationIdIsExposedOnlyForPaidCartAndFollowsReopenedReservation()
    {
        var cart = QuotedCart();
        Map([cart]).Single().Details.ReservationId.Should().BeNull();
        cart.Fail();
        cart.RecordSynchronization(true, null);
        cart.Reopen();
        Quote(cart);
        Map([cart]).Single().Details.ReservationId.Should().BeNull();
        cart.MarkPaid();
        var order = Map([cart], purchases: [Purchase("a", 0, cart), Purchase("b", 30, cart)]).Single().Details;
        order.ReservationId.Should().Be(cart.ReservationId);
        order.ReservationId.Should().NotBe(cart.Id);
        order.CartId.Should().Be(cart.Id);
    }

    [Fact]
    public void NonCartOrdersHaveNoReservationId()
    {
        var topUp = TopUp([new PendingItemSnapshot(PendingItemType.Course, "legacy", 20)]);
        var rows = Map(topUps: [topUp], purchases: [Purchase("standalone", 20)]);
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(row => row.Details.ReservationId == null);
    }

    [Fact]
    public void LegacyTopUpGroupsOnlyDeterministicOwnedPurchasesAndKeepsStableId()
    {
        var topUp = TopUp([new PendingItemSnapshot(PendingItemType.Course, "legacy", 20)]);
        var unrelated = Purchase("legacy", 20);
        var before = Map(topUps: [topUp], purchases: [unrelated]);
        before.Should().HaveCount(2);
        var id = before.Single(row => row.Details.SourceType == "TopUpCheckout").Details.OrderId;
        topUp.Confirm("legacy-confirm");
        Map(topUps: [topUp]).Single().Details.FinancialStatus.Should().Be("RequiresReview");
        var linked = Purchase("legacy", 20, purchaseId: LegacyId(topUp, "legacy"));
        var after = Map(topUps: [topUp], purchases: [linked, unrelated]);
        after.Should().HaveCount(2);
        var order = after.Single(row => row.Details.OrderId == id).Details;
        order.FinancialStatus.Should().Be("Paid");
        order.Items.Single().PurchaseId.Should().Be(linked.Id.Value);
        order.Items.Single().Title.Should().Be("عنوان خرید legacy");
        Set(linked, nameof(CoursePurchase.BuyerId), UserId.New());
        Map(topUps: [topUp], purchases: [linked]).Should().HaveCount(2);
    }

    [Fact]
    public void IndependentTopUpIsExcludedAndStandalonePurchasesAreNotGroupedByTransaction()
    {
        var first = Purchase("a", 10);
        var second = Purchase("b", 20);
        Set(second, nameof(CoursePurchase.LedgerTransactionId), first.LedgerTransactionId);
        var pending = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create("pending", "در انتظار", 10), FinancialScope.TarheElahi);
        var rows = Map(topUps: [TopUp()], purchases: [first, second, pending]);
        rows.Should().HaveCount(3);
        rows.Should().OnlyContain(row => row.Details.SourceType == "Purchase");
        rows.Single(row => row.Details.OrderId.EndsWith(pending.Id.Value.ToString("D")))
            .Details.FinancialStatus.Should().Be("Processing");
    }

    [Fact]
    public void ElapsedTimeDoesNotExpireCartDuringReadAndUpdatesAreStable()
    {
        var cart = QuotedCart();
        Set(cart, nameof(Cart.ExpiresAtUtc), DateTime.UtcNow.AddDays(-1));
        var first = Map([cart]).Single().Details;
        var second = Map([cart]).Single().Details;
        first.FinancialStatus.Should().Be("AwaitingPayment");
        first.Should().BeEquivalentTo(second);
        cart.Fail(expired: true);
        Map([cart]).Single().Details.FinancialStatus.Should().Be("Expired");
    }

    [Fact]
    public async Task HandlerFiltersAfterGroupingAndUsesJwtOwnerWithStablePagination()
    {
        var cart = QuotedCart();
        var purchase = Purchase("standalone", 15);
        Set(purchase, nameof(CoursePurchase.CreatedAtUtc), cart.CreatedAtUtc);
        var snapshot = Snapshot([cart], [], [purchase]);
        var reader = new Mock<IOrderReader>(MockBehavior.Strict);
        reader.Setup(service => service.ReadAsync(_buyer.Id.Value, null, FinancialScope.TarheElahi, default)).ReturnsAsync(snapshot);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(service => service.UserId).Returns(_buyer.Id.Value);
        var handler = new GetMyOrdersQueryHandler(reader.Object, current.Object);
        var page = await handler.Handle(new GetMyOrdersQuery(new OrderFilter(PageSize: 1)), default);
        page.TotalCount.Should().Be(2);
        page.Items.Single().SourceType.Should().Be("Purchase");
        var filtered = await handler.Handle(new GetMyOrdersQuery(new OrderFilter(
            FromUtc: cart.CreatedAtUtc, ToUtc: cart.CreatedAtUtc.AddTicks(1), FinancialStatus: "AwaitingPayment")), default);
        filtered.TotalCount.Should().Be(1);
        (await handler.Handle(new GetMyOrdersQuery(new OrderFilter(
            ToUtc: cart.CreatedAtUtc)), default)).Items.Should().BeEmpty();
        var missing = () => new GetMyOrderQueryHandler(reader.Object, current.Object).Handle(new GetMyOrderQuery($"cart:{Guid.NewGuid():D}"), default);
        await missing.Should().ThrowAsync<NotFoundException>();
        reader.VerifyAll();
    }

    [Fact]
    public async Task ListItemIncludesStoredReferenceRateOnlyForPaidOrders()
    {
        var unpaidCart = QuotedCart();
        var paidPurchase = CoursePurchase.Create(
            _buyer.Id,
            ProductSnapshot.Create("rated-course", "دوره با نرخ", 15, referenceRialPerNoorAtPurchaseTime: 10m),
            FinancialScope.TarheElahi);
        paidPurchase.MarkDebited(Guid.NewGuid());
        Set(paidPurchase, nameof(CoursePurchase.CreatedAtUtc), unpaidCart.CreatedAtUtc.AddMinutes(1));
        var snapshot = Snapshot([unpaidCart], [], [paidPurchase]);
        var reader = new Mock<IOrderReader>(MockBehavior.Strict);
        reader.Setup(service => service.ReadAsync(_buyer.Id.Value, null, FinancialScope.TarheElahi, default)).ReturnsAsync(snapshot);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(service => service.UserId).Returns(_buyer.Id.Value);

        var page = await new GetMyOrdersQueryHandler(reader.Object, current.Object)
            .Handle(new GetMyOrdersQuery(new OrderFilter()), default);

        page.Items.Should().HaveCount(2);
        page.Items.Single(x => x.FinancialStatus == "Paid").ReferenceRialPerNoorAtPurchaseTime.Should().Be(10m);
        page.Items.Single(x => x.FinancialStatus == "AwaitingPayment").ReferenceRialPerNoorAtPurchaseTime.Should().BeNull();
    }

    [Fact]
    public void OrderLevelReferenceRateCoversPhysicalOnlyMixedLegacyMixedAndStandalonePurchase()
    {
        // 1. Physical-only paid cart
        var physicalOnlyCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer-ext", [
            new CartItemInput("product-1", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);
        physicalOnlyCart.SetQuote([new CartQuoteItem("product-1", "Book", 50m, 0m, 0m, 50m, ProductItemType.Product, null, 1)], shippingAmountInNoor: 10m);
        physicalOnlyCart.MarkPaid();
        var physicalOnlyPurchase = PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(),
            physicalOnlyCart.Id, _buyer.Id, "product-1", "Book", 1, 50m, 50m, FinancialScope.TarheElahi,
            referenceRialPerNoorAtPurchaseTime: 1200m);
        physicalOnlyPurchase.MarkDebited(physicalOnlyCart.Id);
        var physicalOnlyDetails = OrderMapping.Build(new OrderSnapshot([physicalOnlyCart], [], [], [], [physicalOnlyPurchase], [])).Single().Details;
        physicalOnlyDetails.ReferenceRialPerNoorAtPurchaseTime.Should().Be(1200m);
        physicalOnlyDetails.ToListItem().ReferenceRialPerNoorAtPurchaseTime.Should().Be(1200m);

        // 2. Mixed paid cart (both have rate)
        var mixedCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer-ext", [
            new CartItemInput("course-1", ProductItemType.Course, 1),
            new CartItemInput("product-2", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);
        mixedCart.SetQuote([
            new CartQuoteItem("course-1", "Course", 100m, 0m, 0m, 100m, ProductItemType.Course, null, 1),
            new CartQuoteItem("product-2", "Book 2", 50m, 0m, 0m, 50m, ProductItemType.Product, null, 1)
        ]);
        mixedCart.MarkPaid();
        var mixedCourse = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create("course-1", "Course", 100m, referenceRialPerNoorAtPurchaseTime: 1500m), FinancialScope.TarheElahi, purchaseId: CoursePurchaseId.New());
        mixedCourse.AttachToCart(mixedCart.Id);
        mixedCourse.MarkDebited(mixedCart.Id);
        var mixedPhysical = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), mixedCart.Id, _buyer.Id, "product-2", "Book 2", 1, 50m, 50m, FinancialScope.TarheElahi, referenceRialPerNoorAtPurchaseTime: 1500m);
        mixedPhysical.MarkDebited(mixedCart.Id);
        var mixedDetails = OrderMapping.Build(new OrderSnapshot([mixedCart], [], [mixedCourse], [], [mixedPhysical], [])).Single().Details;
        mixedDetails.ReferenceRialPerNoorAtPurchaseTime.Should().Be(1500m);

        // 3. Legacy mixed paid cart (course has rate, physical has null) -> keeps course rate
        var legacyCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, "buyer-ext", [
            new CartItemInput("course-legacy", ProductItemType.Course, 1),
            new CartItemInput("product-legacy", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);
        legacyCart.SetQuote([
            new CartQuoteItem("course-legacy", "Course", 100m, 0m, 0m, 100m, ProductItemType.Course, null, 1),
            new CartQuoteItem("product-legacy", "Book", 50m, 0m, 0m, 50m, ProductItemType.Product, null, 1)
        ]);
        legacyCart.MarkPaid();
        var legacyCourse = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create("course-legacy", "Course", 100m, referenceRialPerNoorAtPurchaseTime: 1800m), FinancialScope.TarheElahi, purchaseId: CoursePurchaseId.New());
        legacyCourse.AttachToCart(legacyCart.Id);
        legacyCourse.MarkDebited(legacyCart.Id);
        var legacyPhysical = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), legacyCart.Id, _buyer.Id, "product-legacy", "Book", 1, 50m, 50m, FinancialScope.TarheElahi, referenceRialPerNoorAtPurchaseTime: null);
        legacyPhysical.MarkDebited(legacyCart.Id);
        var legacyDetails = OrderMapping.Build(new OrderSnapshot([legacyCart], [], [legacyCourse], [], [legacyPhysical], [])).Single().Details;
        legacyDetails.ReferenceRialPerNoorAtPurchaseTime.Should().Be(1800m);

        // 4. Standalone physical purchase (SourceType == Purchase)
        var standalone = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), Guid.NewGuid(), _buyer.Id, "product-orphan", "Orphan", 1, 40m, 40m, FinancialScope.TarheElahi, referenceRialPerNoorAtPurchaseTime: 2100m);
        var standaloneDetails = OrderMapping.Build(new OrderSnapshot([], [], [], [], [standalone], [])).Single().Details;
        standaloneDetails.SourceType.Should().Be("Purchase");
        standaloneDetails.ReferenceRialPerNoorAtPurchaseTime.Should().Be(2100m);
        standaloneDetails.ToListItem().ReferenceRialPerNoorAtPurchaseTime.Should().Be(2100m);
    }

    [Theory]
    [InlineData("3", null, null)]
    [InlineData(null, "Returned", null)]
    [InlineData(null, null, "cart")]
    public async Task InvalidStatusAndSourceFiltersAreRejected(string? financial, string? delivery, string? source)
    {
        var validator = new GetMyOrdersQueryValidator();
        var result = await validator.ValidateAsync(new GetMyOrdersQuery(new OrderFilter(
            FinancialStatus: financial, DeliveryStatus: delivery, SourceType: source)));
        result.IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData("cart:00000000-0000-0000-0000-000000000000")]
    [InlineData("cart:ABCDEF01-2345-6789-ABCD-0123456789AB")]
    [InlineData("purchase:garbage")]
    [InlineData("unknown:abcdef01-2345-6789-abcd-0123456789ab")]
    public void InvalidCompositeIdsAreRejected(string value) => OrderIdFormat.IsValid(value).Should().BeFalse();

    [Fact]
    public async Task MissingIdentityDoesNotReadDataAndAdminEndpointRequiresReadPermission()
    {
        var reader = new Mock<IOrderReader>(MockBehavior.Strict);
        var handler = new GetMyOrdersQueryHandler(reader.Object, Mock.Of<ICurrentUserService>());
        var action = () => handler.Handle(new GetMyOrdersQuery(new OrderFilter()), default);
        await action.Should().ThrowAsync<UnauthorizedAccessException>();
        reader.VerifyNoOtherCalls();
        typeof(AdminOrdersController).GetCustomAttribute<AuthorizeAttribute>()!.Policy
            .Should().Be(PolicyNames.RequirePurchasesView);
        typeof(MyOrdersController).GetCustomAttribute<AuthorizeAttribute>().Should().NotBeNull();
    }

    [Fact]
    public async Task AdminDetailsShowCancelledAttemptWithBuyerAndAdminListCountsAttempts()
    {
        var cart = QuotedCart();
        var editorAdmin = User.CreateInitial("admin-editor");
        cart.MarkLastEditedByAdmin(editorAdmin.Id.Value, DateTime.UtcNow);
        var topUp = TopUp();
        cart.AwaitTopUp(topUp.Id.Value);
        topUp.AttachToCart(cart.Id);
        topUp.Reject("پرداخت بانکی انجام نشده است.");
        var snapshot = new OrderSnapshot(
            [cart], [topUp], [],
            [
                new OrderBuyer(_buyer.Id.Value, _buyer.ExternalUserId, null),
                new OrderBuyer(editorAdmin.Id.Value, editorAdmin.ExternalUserId, "مدیر ویرایشگر"),
            ],
            [], []);
        var reader = new Mock<IOrderReader>();
        reader.Setup(item => item.ReadAsync(null, null, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(item => item.UserId).Returns(Guid.NewGuid());
        var orderId = OrderIdFormat.For(OrderSourceType.Cart, cart.Id);

        var details = await new GetAdminOrderQueryHandler(reader.Object, user.Object)
            .Handle(new GetAdminOrderQuery(orderId), default);

        details.BuyerExternalUserId.Should().Be(_buyer.ExternalUserId);
        details.LastEditedByAdminExternalUserId.Should().Be(editorAdmin.ExternalUserId);
        details.Order.FinancialStatus.Should().Be("Failed");
        details.Order.TopUps.Should().ContainSingle().Which.Status.Should().Be("Rejected");
        details.Order.Items.Should().HaveCount(2);

        var page = await new GetAdminOrdersQueryHandler(reader.Object, user.Object)
            .Handle(new GetAdminOrdersQuery(new AdminOrderFilter(FinancialStatus: "Failed")), default);
        page.Items.Should().ContainSingle().Which.TopUpAttemptCount.Should().Be(1);
    }

    [Fact]
    public async Task AdminOrderListIncludesStoredOriginForSingleOriginCart()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId,
            [new CartItemInput("book", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        cart.SetQuote([new CartQuoteItem("book", "Book", 50m, 0m, 0m, 50m, ProductItemType.Product, null, 1)],
            shippingAddress: new ShippingAddress("v1", "P", "C", null, "Street 1", "R", "09120000000"),
            shippingOriginId: "tabriz", shippingOriginLabel: "تبریز");
        var digitalCart = QuotedCart();
        var snapshot = Snapshot([cart, digitalCart], [], []);
        var reader = new Mock<IOrderReader>();
        reader.Setup(item => item.ReadAsync(null, null, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(snapshot);
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(item => item.UserId).Returns(Guid.NewGuid());

        var page = await new GetAdminOrdersQueryHandler(reader.Object, user.Object)
            .Handle(new GetAdminOrdersQuery(new AdminOrderFilter()), default);

        page.Items.Single(item => item.CartId == cart.Id).ShippingOriginLabel.Should().Be("تبریز");
        page.Items.Single(item => item.CartId == digitalCart.Id).ShippingOriginLabel.Should().BeNull();
        OrderMapping.Build(snapshot).Single(row => row.Details.CartId == cart.Id)
            .Details.ShippingOriginLabel.Should().BeNull();
    }

    [Fact]
    public async Task AdminDetailsExposeParcelSelectionWithoutInternalAttemptId()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId,
            [new CartItemInput("book", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        cart.SetQuote([new CartQuoteItem("book", "Book", 50m, 0m, 0m, 50m, ProductItemType.Product, null, 1)]);
        var selection = new ShipmentParcelSelection(new string('A', 64), 5, 750, 6, 1200,
            PhysicalProductPurchase.PostexProvider, ShipmentParcelSelection.SubmittedState, Guid.NewGuid());
        cart.SetShipmentParcelSelection(selection);
        var reader = new Mock<IOrderReader>();
        reader.Setup(item => item.ReadAsync(null, null, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot([cart], [], []));
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(item => item.UserId).Returns(Guid.NewGuid());

        var details = await new GetAdminOrderQueryHandler(reader.Object, user.Object)
            .Handle(new GetAdminOrderQuery(OrderIdFormat.For(OrderSourceType.Cart, cart.Id)), default);

        details.ShipmentParcelSelection.Should().Be(new AdminShipmentParcelSelection(
            selection.ItemsVersion, 5, 750, 6, 1200, selection.Provider, selection.State));
        using var document = System.Text.Json.JsonDocument.Parse(
            System.Text.Json.JsonSerializer.Serialize(details.ShipmentParcelSelection,
                new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
        document.RootElement.TryGetProperty("attemptId", out _).Should().BeFalse();
    }

    [Fact]
    public async Task AdminDetailsRejectsMissingIdentityUnknownOrderAndMalformedId()
    {
        var reader = new Mock<IOrderReader>();
        reader.Setup(item => item.ReadAsync(null, null, It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Snapshot([], [], []));
        var anonymous = new GetAdminOrderQueryHandler(reader.Object, Mock.Of<ICurrentUserService>());
        var missingIdentity = () => anonymous.Handle(
            new GetAdminOrderQuery(OrderIdFormat.For(OrderSourceType.Cart, Guid.NewGuid())), default);
        await missingIdentity.Should().ThrowAsync<UnauthorizedAccessException>();

        var user = new Mock<ICurrentUserService>();
        user.SetupGet(item => item.UserId).Returns(Guid.NewGuid());
        var unknown = () => new GetAdminOrderQueryHandler(reader.Object, user.Object).Handle(
            new GetAdminOrderQuery(OrderIdFormat.For(OrderSourceType.Cart, Guid.NewGuid())), default);
        await unknown.Should().ThrowAsync<NotFoundException>();

        (await new GetAdminOrderQueryValidator().ValidateAsync(new GetAdminOrderQuery("garbage")))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task InvalidPagingDateRangeAndBuyerFilterAreRejected()
    {
        var validator = new GetMyOrdersQueryValidator();
        (await validator.ValidateAsync(new GetMyOrdersQuery(new OrderFilter(Page: int.MaxValue))))
            .IsValid.Should().BeFalse();
        (await validator.ValidateAsync(new GetMyOrdersQuery(new OrderFilter(PageSize: 101))))
            .IsValid.Should().BeFalse();
        var time = DateTimeOffset.UtcNow;
        (await validator.ValidateAsync(new GetMyOrdersQuery(new OrderFilter(FromUtc: time, ToUtc: time))))
            .IsValid.Should().BeFalse();
        var adminValidator = new GetAdminOrdersQueryValidator();
        (await adminValidator.ValidateAsync(new GetAdminOrdersQuery(new AdminOrderFilter(BuyerExternalUserId: " "))))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public void ReadyCartWithSameIdForCourseAndProductMapsBothItemsWithoutThrowing()
    {
        var cart = SameIdCart(productQuantity: 2, productCouponDiscount: 10);

        var order = Map([cart]).Single().Details;

        order.FinancialStatus.Should().Be("AwaitingPayment");
        order.ItemCount.Should().Be(2);
        order.Items.Select(item => item.ItemType).Should()
            .BeEquivalentTo(nameof(ProductItemType.Course), nameof(ProductItemType.Product));
        order.Items.Single(item => item.ItemType == nameof(ProductItemType.Product)).Quantity.Should().Be(2);
        order.CartSummary.Should().NotBeNull();
    }

    [Fact]
    public void PaidCartWithSameIdForCourseAndProductIsPaidWithBothItemsPaid()
    {
        var cart = SameIdCart(productQuantity: 2, productCouponDiscount: 10);
        cart.MarkPaid();
        var course = Purchase("1", 100, cart);
        var product = PhysicalPurchase(cart, "1", quantity: 2, unitPrice: 50, paid: 90);

        var order = Map([cart], purchases: [course], physicalPurchases: [product]).Single().Details;

        order.FinancialStatus.Should().Be("Paid");
        order.Items.Should().HaveCount(2);
        order.Items.Should().OnlyContain(item => item.FinancialStatus == "Paid" && item.PurchaseId != null);
        order.Items.Single(item => item.ItemType == nameof(ProductItemType.Product))
            .FinalAmountInNoor.Should().Be(90);
        order.Items.Single(item => item.ItemType == nameof(ProductItemType.Course))
            .FinalAmountInNoor.Should().Be(100);
    }

    [Fact]
    public void FreeProductInPaidCartIsConsistentAndPaid()
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("free-product", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        cart.SetQuote([new CartQuoteItem("free-product", "کالای رایگان", 50, 0, 50, 0, ProductItemType.Product)]);
        cart.MarkPaid();
        var product = PhysicalPurchase(cart, "free-product", quantity: 1, unitPrice: 50, paid: 0);

        var order = Map([cart], physicalPurchases: [product]).Single().Details;

        order.FinancialStatus.Should().Be("Paid");
        order.Items.Single().FinalAmountInNoor.Should().Be(0);
        order.FinalAmountInNoor.Should().Be(0);
    }

    [Theory]
    [InlineData(3, 50, 90)]
    [InlineData(2, 60, 90)]
    [InlineData(2, 50, 80)]
    public void PaidProductThatDiffersFromCartItemRequiresReview(int quantity, decimal unitPrice, decimal paid)
    {
        var cart = SameIdCart(productQuantity: 2, productCouponDiscount: 10);
        cart.MarkPaid();
        var course = Purchase("1", 100, cart);
        var product = PhysicalPurchase(cart, "1", quantity, unitPrice, paid);

        var order = Map([cart], purchases: [course], physicalPurchases: [product]).Single().Details;

        order.FinancialStatus.Should().Be("RequiresReview");
    }

    [Fact]
    public void PaidPurchaseWithDifferentTypeThanCartItemRequiresReview()
    {
        var courseCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("1", ProductItemType.Course, 1)], null, FinancialScope.TarheElahi);
        courseCart.SetQuote([new CartQuoteItem("1", "دوره", 100, 0, 0, 100)]);
        courseCart.MarkPaid();
        var productInsteadOfCourse = PhysicalPurchase(courseCart, "1", quantity: 1, unitPrice: 100, paid: 100);
        Map([courseCart], physicalPurchases: [productInsteadOfCourse]).Single().Details
            .FinancialStatus.Should().Be("RequiresReview");

        var productCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [new CartItemInput("1", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
        productCart.SetQuote([new CartQuoteItem("1", "کالا", 100, 0, 0, 100, ProductItemType.Product)]);
        productCart.MarkPaid();
        var courseInsteadOfProduct = Purchase("1", 100, productCart);
        Map([productCart], purchases: [courseInsteadOfProduct]).Single().Details
            .FinancialStatus.Should().Be("RequiresReview");
    }

    [Fact]
    public async Task OrderOfAnotherUserIsNotFoundForCurrentUser()
    {
        var otherCart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), "other-buyer", ["a"], null, FinancialScope.TarheElahi);
        var reader = new Mock<IOrderReader>(MockBehavior.Strict);
        reader.Setup(service => service.ReadAsync(_buyer.Id.Value, null, FinancialScope.TarheElahi, default))
            .ReturnsAsync(Snapshot([], [], []));
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(service => service.UserId).Returns(_buyer.Id.Value);

        var action = () => new GetMyOrderQueryHandler(reader.Object, current.Object).Handle(
            new GetMyOrderQuery(OrderIdFormat.For(OrderSourceType.Cart, otherCart.Id)), default);

        await action.Should().ThrowAsync<NotFoundException>();
        reader.VerifyAll();
    }

    [Fact]
    public async Task AdminHandlersListAndShowCartWithSameIdForCourseAndProduct()
    {
        var cart = SameIdCart(productQuantity: 2, productCouponDiscount: 10);
        cart.MarkPaid();
        var snapshot = Snapshot([cart], [], [Purchase("1", 100, cart)],
            [PhysicalPurchase(cart, "1", quantity: 2, unitPrice: 50, paid: 90)]);
        var reader = new Mock<IOrderReader>();
        reader.Setup(item => item.ReadAsync(null, null, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(item => item.UserId).Returns(Guid.NewGuid());

        var page = await new GetAdminOrdersQueryHandler(reader.Object, user.Object)
            .Handle(new GetAdminOrdersQuery(new AdminOrderFilter()), default);
        var details = await new GetAdminOrderQueryHandler(reader.Object, user.Object).Handle(
            new GetAdminOrderQuery(OrderIdFormat.For(OrderSourceType.Cart, cart.Id)), default);

        page.Items.Should().ContainSingle().Which.ItemCount.Should().Be(2);
        details.Order.FinancialStatus.Should().Be("Paid");
        details.Order.Items.Should().HaveCount(2);
    }

    [Fact]
    public async Task AdminListFiltersNeedsCarrierActionAndExposesClosedParcelRefundStatus()
    {
        var pendingReturnCart = SingleProductCart("p-ret", 100);
        var pendingReturnPurchase = ShippedProductPurchase(pendingReturnCart, "p-ret", 100, withShares: true);
        pendingReturnPurchase.MarkCarrierReturned(DateTime.UtcNow.AddHours(-2));

        var pendingAlertCart = SingleProductCart("p-alrt", 100);
        var pendingAlertPurchase = ShippedProductPurchase(pendingAlertCart, "p-alrt", 100, withShares: true);
        pendingAlertPurchase.MarkCarrierAlert(PhysicalProductPurchase.DamagedParcelStatusCode, DateTime.UtcNow.AddHours(-2));

        var notRefundedCart = SingleProductCart("p-notref", 100);
        var notRefundedPurchase = ShippedProductPurchase(notRefundedCart, "p-notref", 100, withShares: true);
        notRefundedPurchase.MarkCarrierReturned(DateTime.UtcNow.AddHours(-3));
        notRefundedPurchase.ResolveCarrierReturn(CarrierReturnResolution.ClosedWithoutSettlement, "Billed", Guid.NewGuid(), DateTime.UtcNow.AddHours(-1));

        var settledCart = SingleProductCart("p-settled", 100);
        var settledPurchase = ShippedProductPurchase(settledCart, "p-settled", 100, withShares: true);
        settledPurchase.MarkCarrierReturned(DateTime.UtcNow.AddHours(-3));
        settledPurchase.ResolveCarrierReturn(CarrierReturnResolution.ClosedWithoutSettlement, "Settled", Guid.NewGuid(), DateTime.UtcNow.AddHours(-1));

        var noSharesCart = SingleProductCart("p-noshares", 100);
        var noSharesPurchase = ShippedProductPurchase(noSharesCart, "p-noshares", 100, withShares: false);
        noSharesPurchase.MarkCarrierReturned(DateTime.UtcNow.AddHours(-3));
        noSharesPurchase.ResolveCarrierReturn(CarrierReturnResolution.ClosedWithoutSettlement, "No shares", Guid.NewGuid(), DateTime.UtcNow.AddHours(-1));

        var refundedCart = SingleProductCart("p-ref", 100);
        var refundedPurchase = ShippedProductPurchase(refundedCart, "p-ref", 100, withShares: true);
        refundedPurchase.MarkCarrierReturned(DateTime.UtcNow.AddHours(-3));
        refundedPurchase.ResolveCarrierReturn(CarrierReturnResolution.ClosedWithoutSettlement, "Refunded", Guid.NewGuid(), DateTime.UtcNow.AddHours(-2));
        refundedPurchase.RecordClosedParcelRefund(new PaymentShares(100, 0), DateTime.UtcNow.AddHours(-1));

        var multiCart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [
            new CartItemInput("m1", ProductItemType.Product, 1),
            new CartItemInput("m2", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);
        multiCart.SetQuote([
            new CartQuoteItem("m1", "کالای ۱", 100, 0, 0, 100, ProductItemType.Product, Quantity: 1),
            new CartQuoteItem("m2", "کالای ۲", 100, 0, 0, 100, ProductItemType.Product, Quantity: 1)
        ]);
        multiCart.MarkPaid();
        var multiPending = ShippedProductPurchase(multiCart, "m1", 100, withShares: true);
        multiPending.MarkCarrierReturned(DateTime.UtcNow.AddHours(-2));
        var multiNotRefunded = ShippedProductPurchase(multiCart, "m2", 100, withShares: true);
        multiNotRefunded.MarkCarrierReturned(DateTime.UtcNow.AddHours(-3));
        multiNotRefunded.ResolveCarrierReturn(CarrierReturnResolution.ClosedWithoutSettlement, "Closed", Guid.NewGuid(), DateTime.UtcNow.AddHours(-1));

        var settledOrderId = OrderIdFormat.For(OrderSourceType.Cart, settledCart.Id);
        var snapshot = new OrderSnapshot(
            [pendingReturnCart, pendingAlertCart, notRefundedCart, settledCart, noSharesCart, refundedCart, multiCart],
            [],
            [],
            [new OrderBuyer(_buyer.Id.Value, _buyer.ExternalUserId, null)],
            [pendingReturnPurchase, pendingAlertPurchase, notRefundedPurchase, settledPurchase, noSharesPurchase, refundedPurchase, multiPending, multiNotRefunded],
            [],
            SettledOrderIds: new HashSet<string>(StringComparer.Ordinal) { settledOrderId });

        var reader = new Mock<IOrderReader>();
        reader.Setup(item => item.ReadAsync(null, null, It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync(snapshot);
        var user = new Mock<ICurrentUserService>();
        user.SetupGet(item => item.UserId).Returns(Guid.NewGuid());
        var handler = new GetAdminOrdersQueryHandler(reader.Object, user.Object);

        var allPage = await handler.Handle(new GetAdminOrdersQuery(new AdminOrderFilter(Page: 1, PageSize: 20)), default);
        allPage.TotalCount.Should().Be(7);
        allPage.Items.Single(x => x.CartId == settledCart.Id).ClosedParcelRefundStatus.Should().Be("ManualReview");
        allPage.Items.Single(x => x.CartId == noSharesCart.Id).ClosedParcelRefundStatus.Should().Be("ManualReview");
        allPage.Items.Single(x => x.CartId == refundedCart.Id).ClosedParcelRefundStatus.Should().Be("Refunded");
        allPage.Items.Single(x => x.CartId == notRefundedCart.Id).ClosedParcelRefundStatus.Should().Be("NotRefunded");

        var actionPage = await handler.Handle(new GetAdminOrdersQuery(new AdminOrderFilter(Page: 1, PageSize: 20, NeedsCarrierAction: true)), default);
        actionPage.TotalCount.Should().Be(4);
        actionPage.Items.Select(x => x.CartId).Should().BeEquivalentTo([
            pendingReturnCart.Id, pendingAlertCart.Id, notRefundedCart.Id, multiCart.Id
        ]);

        var multiRow = actionPage.Items.Single(x => x.CartId == multiCart.Id);
        multiRow.CarrierReturnStatus.Should().Be("PendingReview");
        multiRow.ClosedParcelRefundStatus.Should().Be("NotRefunded");
    }

    private Cart SingleProductCart(string productId, decimal price)
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [
            new CartItemInput(productId, ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);
        cart.SetQuote([new CartQuoteItem(productId, "کالا", price, 0, 0, price, ProductItemType.Product, Quantity: 1)]);
        cart.MarkPaid();
        return cart;
    }

    private PhysicalProductPurchase ShippedProductPurchase(Cart cart, string productId, decimal paid, bool withShares)
    {
        var purchase = PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(), cart.Id, _buyer.Id, productId, "کالا", 1, paid, paid, FinancialScope.TarheElahi);
        purchase.MarkDebited(Guid.NewGuid());
        if (withShares)
        {
            purchase.RecordPaymentShares(new PaymentShares(paid, 0));
        }
        purchase.MarkShipped("1234567890", "Manual", null);
        return purchase;
    }

    private Cart SameIdCart(int productQuantity, decimal productCouponDiscount)
    {
        var cart = Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, [
            new CartItemInput("1", ProductItemType.Course, 1),
            new CartItemInput("1", ProductItemType.Product, productQuantity)
        ], null, FinancialScope.TarheElahi);
        var productLineTotal = productQuantity * 50m;
        cart.SetQuote([
            new CartQuoteItem("1", "دوره", 100, 0, 0, 100),
            new CartQuoteItem("1", "کالا", 50, 0, productCouponDiscount,
                productLineTotal - productCouponDiscount, ProductItemType.Product, Quantity: productQuantity)
        ]);
        return cart;
    }

    private PhysicalProductPurchase PhysicalPurchase(
        Cart cart, string productId, int quantity, decimal unitPrice, decimal paid)
    {
        var purchase = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), cart.Id, _buyer.Id, productId, "کالا", quantity, unitPrice, paid, FinancialScope.TarheElahi);
        if (paid == 0)
        {
            purchase.MarkFree(cart.Id);
        }
        else
        {
            purchase.MarkDebited(Guid.NewGuid());
        }

        return purchase;
    }

    private Cart CreateCart(params string[] ids) =>
        Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, ids, null, FinancialScope.TarheElahi);

    private Cart QuotedCart()
    {
        var cart = CreateCart("a", "b");
        Quote(cart);
        return cart;
    }

    private static void Quote(Cart cart) => cart.SetQuote([
        new CartQuoteItem("a", "دوره الف", 100, 0, 100, 0),
        new CartQuoteItem("b", "دوره ب", 40, 10, 0, 30)]);

    private TopUpRequest TopUp(IReadOnlyList<PendingItemSnapshot>? items = null) =>
        TopUpRequest.CreateGateway(_buyer.Id, 20, 1000, FinancialScope.TarheElahi, items);

    private CoursePurchase Purchase(string course, decimal amount, Cart? cart = null, CoursePurchaseId? purchaseId = null)
    {
        var purchase = CoursePurchase.Create(_buyer.Id, ProductSnapshot.Create(course, $"عنوان خرید {course}", amount, isFree: amount == 0), FinancialScope.TarheElahi, isFree: amount == 0, purchaseId: purchaseId);
        if (cart is not null)
        {
            purchase.AttachToCart(cart.Id);
        }
        purchase.MarkDebited(Guid.NewGuid());
        return purchase;
    }

    private IReadOnlyList<OrderReadRow> Map(
        Cart[]? carts = null, TopUpRequest[]? topUps = null, CoursePurchase[]? purchases = null,
        PhysicalProductPurchase[]? physicalPurchases = null) =>
        OrderMapping.Build(Snapshot(carts ?? [], topUps ?? [], purchases ?? [], physicalPurchases ?? []));

    private OrderSnapshot Snapshot(
        Cart[] carts, TopUpRequest[] topUps, CoursePurchase[] purchases,
        PhysicalProductPurchase[]? physicalPurchases = null) =>
        new(carts, topUps, purchases, [new OrderBuyer(_buyer.Id.Value, _buyer.ExternalUserId, null)],
            physicalPurchases ?? [], []);

    private static CoursePurchaseId LegacyId(TopUpRequest topUp, string course) => new(new Guid(
        SHA256.HashData(Encoding.UTF8.GetBytes($"{topUp.Id.Value:N}:{course}")).AsSpan(0, 16)));

    private static void Set(object entity, string property, object? value) =>
        entity.GetType().GetProperty(property)!.DeclaringType!.GetProperty(property)!.SetValue(entity, value);
}
