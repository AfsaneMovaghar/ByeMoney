using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using FluentAssertions;

namespace ByeMoney.UnitTests;

public sealed class CheckoutBatchTests
{
    internal static CartItemInput[] Selection() =>
        [new("first", ProductItemType.Product, 2), new("second", ProductItemType.Product), new("book")];

    internal static CheckoutBatch NewBatch() =>
        CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", FinancialScope.TarheElahi, Selection(), " off ");

    internal static ShippingAddress Address() =>
        new("address-v1", "Province", "City", null, "Full address", "Buyer", "123", "city-id");

    internal static CheckoutBatchGroupQuote[] Quotes()
    {
        var parcel = new ParcelFacts(500, 20, 20, 20, 1000, false, 2);
        return
        [
            new("origin:tabriz", Guid.NewGuid(), Guid.NewGuid(), "tabriz", "Tabriz", "fixed", 1, 3, null, false,
                [new("first", "First", 100, 20, 30, 150, ProductItemType.Product, Quantity: 2, Parcel: parcel,
                    UnitSupplyCostAmount: 0, UnitSupplyCostCurrency: "IRR")], new(200, 20, 30, 10, 160)),
            new("origin:ramsar", Guid.NewGuid(), Guid.NewGuid(), "ramsar", "Ramsar", "free", 2, null, 120, false,
                [new("second", "Second", 50, 5, 10, 35, ProductItemType.Product, Parcel: parcel)], new(50, 5, 10, 0, 35)),
            new("digital", Guid.NewGuid(), Guid.NewGuid(), null, null, null, null, null, null, false,
                [new("book", "Book", 80, 0, 10, 70)], new(80, 0, 10, 0, 70))
        ];
    }

    internal static Guid SetQuote(CheckoutBatch batch, CheckoutBatchGroupQuote[]? quotes = null)
    {
        var version = Guid.NewGuid();
        batch.SetQuote(version, DateTime.UtcNow.AddMinutes(15), Address(), Address().Version,
            quotes ?? Quotes(), new(330, 25, 50, 10, 265));
        return version;
    }

    [Fact]
    public void RepeatedSelectionMatchesOnlySameNormalizedSelectionAndOwner()
    {
        var batch = NewBatch();
        var same = CheckoutBatch.Create(batch.Id, batch.BuyerId.Value, batch.BuyerExternalUserId,
            batch.ScopeId, Selection().Reverse(), "OFF");
        var different = CheckoutBatch.Create(batch.Id, batch.BuyerId.Value, batch.BuyerExternalUserId,
            batch.ScopeId, [.. Selection().Take(2), new("book", ProductItemType.CourseChapter)], "OFF");

        batch.Matches(same).Should().BeTrue();
        batch.Matches(different).Should().BeFalse();
    }

    [Fact]
    public void DigitalLinesCannotShareAPurchaseIdentifier()
    {
        var create = () => CheckoutBatch.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer",
            FinancialScope.TarheElahi, [new("same"), new("same", ProductItemType.CourseChapter)], null);

        create.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void InvalidQuoteCannotPartiallyFreezeTheBatch()
    {
        var batch = NewBatch();
        var quotes = Quotes();
        quotes[1] = quotes[1] with { Totals = new(50, 5, 10, 1, 35) };

        var invalid = () => SetQuote(batch, quotes);
        invalid.Should().Throw<ArgumentException>();
        batch.Status.Should().Be(CheckoutBatchStatus.Preparing);
        batch.QuoteVersion.Should().BeNull();
        batch.Groups.Should().BeEmpty();
    }

    [Fact]
    public void OnlyAcceptedQuoteAndConfirmedLinkedTopUpCanCreatePaidChildren()
    {
        var batch = NewBatch();
        var quotes = Quotes();
        var version = SetQuote(batch, quotes);
        var topUp = TopUpRequest.CreateGateway(batch.BuyerId, 25, 10, batch.ScopeId);
        var staleQuote = () => batch.AwaitTopUp(Guid.NewGuid(), topUp);
        staleQuote.Should().Throw<InvalidOperationException>();
        batch.AwaitTopUp(version, topUp);
        topUp.IsOrderLinkedForScope(batch.ScopeId).Should().BeTrue();
        var pending = () => batch.BeginFinalizing(version, topUp);
        pending.Should().Throw<InvalidOperationException>();
        topUp.ConfirmGateway("transaction", "reference", "SEP").IsSuccess.Should().BeTrue();

        batch.BeginFinalizing(version, topUp);
        var orders = batch.MarkPaid(version);

        batch.Status.Should().Be(CheckoutBatchStatus.Paid);
        batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.CommitPending);
        batch.PaymentOperationId.Should().Be(batch.Id);
        orders.Sum(x => x.Total).Should().Be(265);
        orders.Should().OnlyContain(x => x.CheckoutBatchId == batch.Id && x.TopUpRequestId == null && x.Status == CartStatus.Paid);
        orders.Select(x => x.ReservationId).Should().BeEquivalentTo(quotes.Select(x => x.ReservationId));
        orders.Single(x => x.ShippingOriginId is null).ShippingAddress.Should().BeNull();

        var repeat = () => batch.MarkPaid(version);
        repeat.Should().Throw<InvalidOperationException>();
        var cancelPaid = () => batch.Close(CheckoutBatchStatus.Cancelled, "CANCELLED");
        cancelPaid.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void ClosedBatchCannotBeRevivedByLateQuoteOrPayment()
    {
        var batch = NewBatch();
        batch.Close(CheckoutBatchStatus.Cancelled, null);
        var lateQuote = () => SetQuote(batch);
        lateQuote.Should().Throw<InvalidOperationException>();
        batch.IsActive.Should().BeFalse();
        batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.ReleasePending);

        batch.RecordRecovery(null, null);
        batch.SyncStatus.Should().Be(CheckoutBatchSyncStatus.Synced);
        batch.RecoveryAttempts.Should().Be(1);
    }

    [Fact]
    public void ExistingCartTopUpCannotBeLinkedToBatch()
    {
        var batch = NewBatch();
        var version = SetQuote(batch);
        var topUp = TopUpRequest.CreateGateway(batch.BuyerId, 25, 10, batch.ScopeId);
        topUp.AttachToCart(Guid.NewGuid());

        var attach = () => batch.AwaitTopUp(version, topUp);
        attach.Should().Throw<InvalidOperationException>();
        batch.Status.Should().Be(CheckoutBatchStatus.Ready);
        topUp.CheckoutBatchId.Should().BeNull();
    }
}
