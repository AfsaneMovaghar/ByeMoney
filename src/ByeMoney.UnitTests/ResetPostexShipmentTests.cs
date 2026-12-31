using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Commands.ResetPostexShipment;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using FluentAssertions;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class ResetPostexShipmentTests
{
    [Theory]
    [InlineData(11307, 8, true)]
    [InlineData(11310, 8, true)]
    [InlineData(11216, 5, true)]
    [InlineData(11216, 8, false)]
    public async Task UnconfirmedOrUnrelatedParcelCannotBeReset(int status, int parent, bool correctOrder)
    {
        var fixture = new Fixture(status, parent, correctOrder);
        await fixture.RunAsync().Should().ThrowAsync<ConflictDomainException>();
        fixture.Purchase.DeliveryStatus.Should().Be(PhysicalDeliveryStatus.Shipped);
        fixture.Cart.ActualCarrierCostIrr.Should().Be(90000);
        fixture.Cart.CancelledPostexShipment.Should().BeNull();
        fixture.Cart.LastEditedByAdminUserId.Should().BeNull();
        fixture.Unit.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Theory]
    [InlineData(11307, 5, true)]
    [InlineData(11307, 8, false)]
    [InlineData(11310, 8, true)]
    [InlineData(11304, 8, true)]
    [InlineData(11305, 8, true)]
    [InlineData(11202, 4, true)]
    public async Task TicketDoesNotBypassCarrierProof(int status, int parent, bool correctOrder)
    {
        var fixture = new Fixture(status, parent, correctOrder);
        await fixture.RunAsync("ticket-1").Should().ThrowAsync<ConflictDomainException>();
        fixture.Cart.CancelledPostexShipment.Should().BeNull();
        fixture.Cart.LastEditedByAdminUserId.Should().BeNull();
        fixture.Unit.Verify(x => x.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task PendingCancellationDoesNotBlockManualShipmentButRefundRequiresVerifiedFinalCancellation()
    {
        var fixture = new Fixture(11307, 8, true);
        await fixture.RunAsync(" ticket-1 ")();
        var history = fixture.Cart.CancelledPostexShipment!;
        history.StatusCode.Should().Be(11307);
        fixture.Cart.LastEditedByAdminUserId.Should().Be(history.ResetBy);
        history.CancellationStatus.Should().Be("PendingCancellationConfirmation");
        history.CancellationRequestNumber.Should().Be("ticket-1");
        fixture.Purchase.MarkShipped("NEW", PhysicalProductPurchase.ManualProvider);
        fixture.Cart.RecordActualCarrierCost(50000, "IRR", DateTime.UtcNow);
        await fixture.ConfirmAsync().Should().ThrowAsync<ConflictDomainException>();
        await fixture.RefundAsync().Should().ThrowAsync<ConflictDomainException>();
        fixture.Status = 11216;
        await fixture.ConfirmAsync()();
        await fixture.ConfirmAsync()();
        fixture.Cart.CancelledPostexShipment!.CancellationStatus.Should().Be("ConfirmedCancelled");
        fixture.Cart.CancelledPostexShipment.StatusCode.Should().Be(11307);
        fixture.Cart.CancelledPostexShipment.CancellationConfirmedAtUtc.Should().NotBeNull();
        await fixture.RefundAsync()();
        fixture.Cart.CancelledPostexShipment.RefundConfirmedAtUtc.Should().NotBeNull();
        fixture.Cart.ActualCarrierCostIrr.Should().Be(50000);
        fixture.Purchase.TrackingCode.Should().Be("NEW");
    }

    [Fact]
    public async Task PendingCancellationCannotResetResolvedReturn()
    {
        var fixture = new Fixture(11307, 8, true);
        fixture.Purchase.ResolveCarrierReturn(CarrierReturnResolution.ClosedWithoutSettlement, "resolved",
            Guid.NewGuid(), DateTime.UtcNow);
        await fixture.RunAsync("ticket").Should().ThrowAsync<ConflictDomainException>();
        fixture.Cart.CancelledPostexShipment.Should().BeNull();
        fixture.Cart.LastEditedByAdminUserId.Should().BeNull();
    }

    [Fact]
    public void OldArchiveWithoutNewFieldsIsStillConfirmed()
    {
        var history = System.Text.Json.JsonSerializer.Deserialize<CancelledPostexShipment>(
            """{"ParcelId":"old","StatusCode":11216,"ParentCode":8,"Reason":"old","Items":[]}""");
        history!.CancellationStatus.Should().Be("ConfirmedCancelled");
        history.CancellationRequestNumber.Should().BeNull();
    }

    [Fact]
    public async Task ConfirmedCancellationArchivesCostAndDoesNotTouchNewManualShipmentOnReplay()
    {
        var fixture = new Fixture(11216, 8, true);
        await fixture.RunAsync()();
        fixture.Cart.CancelledPostexShipment!.CostIrr.Should().Be(90000);
        fixture.Cart.ActualCarrierCostIrr.Should().BeNull();
        fixture.Cart.Status.Should().Be(CartStatus.Paid);
        fixture.Purchase.DeliveryStatus.Should().Be(PhysicalDeliveryStatus.Preparing);
        fixture.Purchase.MarkShipped("NEW", PhysicalProductPurchase.ManualProvider);
        fixture.Cart.RecordActualCarrierCost(50000, "IRR", DateTime.UtcNow);
        await fixture.RunAsync()();
        fixture.Purchase.TrackingCode.Should().Be("NEW");
        fixture.Cart.ActualCarrierCostIrr.Should().Be(50000);
        fixture.Cart.CancelledPostexShipment.CostIrr.Should().Be(90000);
        fixture.Cart.ConfirmCancelledPostexRefund(Guid.NewGuid(), "confirmed", DateTime.UtcNow);
        fixture.Cart.CancelledPostexShipment.RefundConfirmedAtUtc.Should().NotBeNull();
        fixture.Cart.ActualCarrierCostIrr.Should().Be(50000);
    }

    private sealed class Fixture
    {
        public Cart Cart { get; }
        public PhysicalProductPurchase Purchase { get; }
        public Mock<IUnitOfWork> Unit { get; } = new();
        private readonly ResetPostexShipmentCommandHandler _handler;
        private readonly ConfirmPostexCancellationCommandHandler _confirmHandler;
        private readonly ConfirmPostexRefundCommandHandler _refundHandler;
        public int Status { get; set; }

        public Fixture(int status, int parent, bool correctOrder)
        {
            Status = status;
            var buyer = Guid.NewGuid();
            var cartId = Guid.NewGuid();
            Cart = Cart.Create(cartId, buyer, "buyer",
                [new CartItemInput("book", ProductItemType.Product, 1)], null, FinancialScope.TarheElahi);
            Cart.SetQuote([new CartQuoteItem("book", "Book", 100, 0, 0, 100, ProductItemType.Product)]);
            Cart.MarkPaid();
            Cart.RecordActualCarrierCost(90000, "IRR", DateTime.UtcNow);
            Purchase = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), cartId,
                new UserId(buyer), "book", "Book", 1, 100, 100, FinancialScope.TarheElahi);
            Purchase.MarkShipped("OLD", PhysicalProductPurchase.PostexProvider, "12345");
            Purchase.MarkCarrierReturned(DateTime.UtcNow);

            var store = new Mock<IPhysicalDeliveryStore>();
            store.Setup(x => x.FindCartOwnerAsync(cartId, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new PhysicalPurchaseOwner(buyer, cartId));
            store.Setup(x => x.GetCartForUpdateAsync(cartId, It.IsAny<CancellationToken>())).ReturnsAsync(Cart);
            store.Setup(x => x.GetPurchasesAsync(cartId, It.IsAny<CancellationToken>()))
                .ReturnsAsync([Purchase]);
            store.Setup(x => x.ExecuteLockedAsync(buyer, cartId, It.IsAny<Func<Task<bool>>>(), It.IsAny<CancellationToken>()))
                .Returns<Guid, Guid, Func<Task<bool>>, CancellationToken>((_, _, work, _) => work());
            var shipment = new Mock<IShipmentProviderClient>();
            shipment.SetupGet(x => x.Provider).Returns(PhysicalProductPurchase.PostexProvider);
            shipment.SetupGet(x => x.IsConfigured).Returns(true);
            shipment.Setup(x => x.GetParcelAsync($"BM-{cartId:N}", It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ShipmentCreateResult(ShipmentCreateOutcome.Created, "12345",
                    CustomOrderNo: correctOrder ? $"BM-{cartId:N}" : "another-order"));
            var tracking = new Mock<ITrackingProviderClient>();
            tracking.SetupGet(x => x.Provider).Returns(PhysicalProductPurchase.PostexProvider);
            tracking.SetupGet(x => x.IsConfigured).Returns(true);
            tracking.Setup(x => x.GetTrackingAsync(It.IsAny<TrackingLookup>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => new TrackingResult(TrackingOutcome.Returned, StatusCode: Status, ParentCode: parent));
            var user = new Mock<ICurrentUserService>();
            user.SetupGet(x => x.UserId).Returns(Guid.NewGuid());
            _handler = new ResetPostexShipmentCommandHandler(store.Object, [shipment.Object], [tracking.Object],
                user.Object, Mock.Of<IShippingRegionAccessService>(), Unit.Object);
            _confirmHandler = new ConfirmPostexCancellationCommandHandler(store.Object, [shipment.Object], [tracking.Object],
                user.Object, Mock.Of<IShippingRegionAccessService>(), Unit.Object);
            _refundHandler = new ConfirmPostexRefundCommandHandler(store.Object, user.Object,
                Mock.Of<IShippingRegionAccessService>(), Unit.Object);
        }

        public Func<Task> RunAsync(string? requestNumber = null) => () =>
            _handler.Handle(new ResetPostexShipmentCommand(Cart.Id, "12345", "اشتباه", true, requestNumber), CancellationToken.None);
        public Func<Task> ConfirmAsync() => () =>
            _confirmHandler.Handle(new ConfirmPostexCancellationCommand(Cart.Id, "12345"), CancellationToken.None);
        public Func<Task> RefundAsync() => () =>
            _refundHandler.Handle(new ConfirmPostexRefundCommand(Cart.Id, "evidence"), CancellationToken.None);
    }
}
