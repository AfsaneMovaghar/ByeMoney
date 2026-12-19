using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using static ByeMoney.UnitTests.CheckoutBatchTests;

namespace ByeMoney.UnitTests;

public sealed class BatchRecoveryTests
{
    private sealed class Reply(object payload, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public List<JsonElement> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Bodies.Add(await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: ct));
            return new HttpResponseMessage(status) { Content = JsonContent.Create(payload) };
        }
    }

    [Fact]
    public async Task ActualWireAddressUsesQuoteVersionAndRejectsContradictoryVersion()
    {
        var b = NewBatch();
        SetQuote(b);
        var quote = BatchView.From(new(b, null, [])).Quote!;
        var fresh = NewBatch();
        var payload = new
        {
            reservationSetId = fresh.Id,
            buyerExternalUserId = fresh.BuyerExternalUserId,
            state = "reserved",
            b.QuoteVersion,
            b.ExpiresAtUtc,
            quote,
            shippingAddress = new { province = "p", city = "c", cityDocumentId = "id", postalCode = (string?)null,
                fullAddress = "street", recipientName = "buyer", recipientPhone = "123" },
            details = b.Groups.Select(g => new GroupFacts(g.GroupKey, g.ReservationId, g.ShippingOriginCityId,
                g.PackagingAmountInNoor, g.EstimatedCarrierCostIrr, g.RequestPostexPackaging,
                g.Items.Select(i => new LineFacts(CheckoutBatch.ItemTypeKey(i.Type), i.ExternalItemId,
                    i.UnitSupplyCostAmount, i.UnitSupplyCostCurrency, i.Parcel)).ToArray()))
        };
        using var http = new HttpClient(new Reply(payload)) { BaseAddress = new Uri("https://strapi.test/") };
        var reserved = await new BatchReservations(http).Prepare(fresh, default);
        var invalid = reserved with { ShippingAddress = reserved.ShippingAddress with { Version = "other" } };
        Assert.Throws<ArgumentException>(() => invalid.Freeze(fresh));
        reserved.Freeze(fresh);
        fresh.ShippingAddress!.Version.Should().Be(quote.AddressVersion);
        fresh.Totals.Should().Be(b.Totals);
    }

    [Fact]
    public void ClientCannotOverrideMoney()
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<ByeMoney.API.Controllers.PayBody>(
            """{"quoteVersion":"00000000-0000-0000-0000-000000000001","amount":1}""", JsonSerializerOptions.Web));
    }

    [Fact]
    public async Task CommitSendsTheActualOrderIdSeparatelyFromTheReservationId()
    {
        var batch = NewBatch();
        var version = SetQuote(batch);
        batch.BeginFinalizing(version);
        var orders = batch.MarkPaid(version);
        var view = BatchView.From(new(batch, null, orders));
        using var reply = new Reply(new { reservationSetId = batch.Id, state = "committed" });
        using var http = new HttpClient(reply) { BaseAddress = new Uri("https://strapi.test/") };
        var reservations = new BatchReservations(http);

        await reservations.Transition(batch, "commit", default);
        await reservations.Transition(batch, "commit", default);

        reply.Bodies.Should().HaveCount(2);
        reply.Bodies[1].GetRawText().Should().Be(reply.Bodies[0].GetRawText());
        var groups = reply.Bodies[0].GetProperty("groups").EnumerateArray().ToArray();
        groups.Should().HaveSameCount(orders);
        foreach (var group in groups)
        {
            var orderRef = view.Orders.Single(o => o.GroupKey == group.GetProperty("groupKey").GetString());
            var cartId = group.GetProperty("cartId").GetGuid();
            var reservationId = group.GetProperty("reservationId").GetGuid();
            cartId.Should().Be(orderRef.CartId).And.NotBe(reservationId);
            reservationId.Should().Be(orders.Single(o => o.Id == cartId).ReservationId);
            group.GetProperty("purchaseIds").EnumerateArray().Select(p => p.GetGuid())
                .Should().Equal(orderRef.PurchaseIds);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RouteChangedClosesTheBatchInsteadOfWaitingForExpiryOrPayment(bool interactive)
    {
        var batch = NewBatch();
        var error = new BatchError(CartErrorCodes.RouteChanged, "Checkout route changed.", batch.Id, []);
        using var http = new HttpClient(new Reply(error, HttpStatusCode.Conflict)) { BaseAddress = new Uri("https://strapi.test/") };
        var reservations = new BatchReservations(http);
        var read = new CheckoutBatchRead(batch, null, []);
        var tx = new Mock<IBatchTransaction>();
        tx.Setup(t => t.Run(batch, It.IsAny<Action<CheckoutBatch>>(), default))
            .Callback<CheckoutBatch, Action<CheckoutBatch>, CancellationToken>((current, change, _) => change(current))
            .Returns(Task.CompletedTask);
        var store = new Mock<ICheckoutBatchStore>();
        store.Setup(s => s.FindAsync(batch.Id, batch.BuyerId.Value, batch.ScopeId, default)).ReturnsAsync(read);
        var remote = new Mock<IBatchReservations>();
        remote.Setup(r => r.Prepare(batch, default)).Returns(() => reservations.Prepare(batch, default));
        remote.Setup(r => r.Transition(batch, "release", default)).Returns(Task.CompletedTask);
        var processor = new BatchProcessor(store.Object, tx.Object, remote.Object, NullLogger<BatchProcessor>.Instance);

        if (interactive)
        {
            var conflict = await Assert.ThrowsAsync<ReservationException>(() => processor.Process(read, default, interactive: true));
            conflict.Error.Code.Should().Be(CartErrorCodes.RouteChanged);
            batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.ReleasePending);
        }
        await processor.Recover(read, default);

        var view = BatchView.From(read);
        view.Status.Should().Be(nameof(CheckoutBatchStatus.Failed));
        view.ReasonCode.Should().Be(CartErrorCodes.RouteChanged);
        view.TopUpRequestId.Should().BeNull();
        view.Quote.Should().BeNull();
        view.Orders.Should().BeEmpty();
        batch.IsActive.Should().BeFalse();
        batch.ExpiresAtUtc.Should().BeAfter(DateTime.UtcNow);
        batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.Synced);
        remote.Verify(r => r.Prepare(batch, default), Times.Once);
        remote.Verify(r => r.Transition(batch, "release", default), Times.Once);
        tx.Verify(t => t.Pay(It.IsAny<CheckoutBatch>(), It.IsAny<Func<CheckoutBatch, TopUpRequest?, BatchFunds, BatchWrite>>(), default), Times.Never);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RestartAfterRemoteTimeoutOnlyRetriesPendingStep(bool afterDebit)
    {
        var b = NewBatch();
        var version = SetQuote(b);
        b.BeginFinalizing(version);
        var orders = afterDebit ? b.MarkPaid(version) : [];
        var read = new CheckoutBatchRead(b, null, orders);
        var tx = new Mock<IBatchTransaction>();
        tx.Setup(t => t.Run(b, It.IsAny<Action<CheckoutBatch>>(), default))
            .Callback<CheckoutBatch, Action<CheckoutBatch>, CancellationToken>((x, change, _) => change(x))
            .Returns(Task.CompletedTask);
        var store = new Mock<ICheckoutBatchStore>();
        store.Setup(s => s.FindAsync(b.Id, b.BuyerId.Value, b.ScopeId, default)).ReturnsAsync(read);
        var remote = new Mock<IBatchReservations>();
        var action = afterDebit ? "commit" : "check";
        remote.SetupSequence(x => x.Transition(b, action, default))
            .ThrowsAsync(new HttpRequestException()).Returns(Task.CompletedTask);
        BatchProcessor Restart() => new(store.Object, tx.Object, remote.Object, NullLogger<BatchProcessor>.Instance);
        await Restart().Process(read, default);
        b.NextAttemptAtUtc.Should().NotBeNull();
        b.Status.Should().Be(afterDebit ? CheckoutBatchStatus.Paid : CheckoutBatchStatus.Finalizing);
        if (!afterDebit)
        {
            tx.Setup(t => t.Pay(b, It.IsAny<Func<CheckoutBatch, TopUpRequest?, BatchFunds, BatchWrite>>(), default))
                .Callback(() => b.MarkPaid(version)).Returns(Task.CompletedTask);
        }
        await Restart().Process(read, default);
        b.SyncStatus.Should().Be(CheckoutBatchSyncStatus.Synced);
        tx.Verify(t => t.Pay(b, It.IsAny<Func<CheckoutBatch, TopUpRequest?, BatchFunds, BatchWrite>>(), default),
            Times.Exactly(afterDebit ? 0 : 1));
    }
}
