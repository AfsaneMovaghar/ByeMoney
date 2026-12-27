using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Services;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using FluentAssertions;
using static ByeMoney.UnitTests.CheckoutBatchTests;

namespace ByeMoney.UnitTests;

public sealed class BatchSettlementTests
{
    private static BatchFunds Funds(CheckoutBatch b, decimal regular, decimal gift = 0)
    {
        var account = Account.CreateUserAccount(b.BuyerId, b.ScopeId);
        var wallet = Wallet.Create(account.Id, b.BuyerId, b.ScopeId);
        if (regular > 0)
        {
            wallet.ApplyCredit(regular);
        }
        if (gift > 0)
        {
            wallet.ApplyGiftCredit(gift);
        }
        return new(new(account, wallet), Account.CreateSystemAccount(b.ScopeId), 137, true);
    }

    [Theory]
    [InlineData(300, 0)]
    [InlineData(200, 100)]
    [InlineData(0, 265)]
    public void SingleDebitBalancesAllOrdersAndShipping(int regular, int gift)
    {
        var b = NewBatch();
        SetQuote(b);
        var funds = Funds(b, regular, gift);
        BatchSettlement.Apply(b, null, funds).Charge.Should().BeNull();
        var payments = BatchSettlement.Apply(b, null, funds).Payments!;
        payments.Should().HaveCount(3);
        var physical = payments.Where(p => p.Order!.ShippingAddress != null).ToArray();
        physical[0].Order!.ShippingAddress.Should().NotBeSameAs(physical[1].Order!.ShippingAddress);
        var ledger = payments.SelectMany(p => p.LedgerEntries).ToArray();
        ledger.Where(e => e.Amount < 0).Sum(e => e.Amount).Should().Be(-265);
        ledger.GroupBy(e => (e.ReferenceId, e.BalanceType)).Should().OnlyContain(g => g.Sum(e => e.Amount) == 0);
        funds.Wallet.Wallet.TotalBalance.Should().Be(regular + gift - 265);
        payments.SelectMany(p => p.PhysicalPurchases).Should().OnlyContain(p =>
            p.RegularAmountInNoor + p.GiftAmountInNoor == p.PaidAmountInNoor);
        var repeat = () => BatchSettlement.Apply(b, null, funds);
        repeat.Should().Throw<InvalidOperationException>();
        funds.Wallet.Wallet.TotalBalance.Should().Be(regular + gift - 265);
    }

    [Fact]
    public void ZeroPriceCreatesOrdersWithoutLedger()
    {
        var b = NewBatch();
        var zero = new CheckoutBatchTotals(0, 0, 0, 0, 0);
        var groups = Quotes().Select(g => g with
        {
            Totals = zero,
            PackagingAmountInNoor = null,
            Items = g.Items.Select(i => i with { BasePriceInNoor = 0, ItemDiscountInNoor = 0,
                CouponDiscountInNoor = 0, PriceInNoor = 0 }).ToArray()
        }).ToArray();
        b.SetQuote(Guid.NewGuid(), DateTime.UtcNow.AddMinutes(5), Address(), Address().Version, groups, zero);
        var funds = Funds(b, 0);
        BatchSettlement.Apply(b, null, funds).Charge.Should().BeNull();
        var payments = BatchSettlement.Apply(b, null, funds).Payments!;
        payments.Should().HaveCount(3);
        payments.SelectMany(p => p.LedgerEntries).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TopUpIsCreatedOnceAndBalanceIsRechecked(bool available)
    {
        var b = NewBatch();
        SetQuote(b);
        var funds = Funds(b, 160);
        var top = BatchSettlement.Apply(b, null, funds).Charge!;
        top.AmountRial.Should().Be(14385);
        BatchSettlement.Apply(b, top, funds).Charge.Should().BeNull();
        top.ConfirmGateway("tx", "ref", "SEP").IsSuccess.Should().BeTrue();
        funds.Wallet.Wallet.ApplyCredit(105);
        if (!available)
        {
            funds.Wallet.Wallet.ApplyDebit(1);
        }
        BatchSettlement.Apply(b, top, funds).Charge.Should().BeNull();
        if (available)
        {
            BatchSettlement.Apply(b, top, funds).Payments.Should().HaveCount(3);
            funds.Wallet.Wallet.TotalBalance.Should().Be(0);
        }
        else
        {
            b.ReasonCode.Should().Be("INSUFFICIENT_BALANCE");
            funds.Wallet.Wallet.TotalBalance.Should().Be(264);
        }
    }

    [Fact]
    public void GatewayReferenceIsSharedAcrossPaidOrdersWithoutChangingOrderProjection()
    {
        var batch = NewBatch();
        SetQuote(batch);
        var funds = Funds(batch, 160);
        var topUp = BatchSettlement.Apply(batch, null, funds).Charge!;
        topUp.ConfirmGateway("batch-reference", "123456789012", "SEP").IsSuccess.Should().BeTrue();
        funds.Wallet.Wallet.ApplyCredit(105);
        BatchSettlement.Apply(batch, topUp, funds);
        var payments = BatchSettlement.Apply(batch, topUp, funds).Payments!;
        var snapshot = new ByeMoney.Application.Modules.Purchases.Orders.DTOs.OrderSnapshot(
            payments.Select(p => p.Order!).ToArray(), [topUp],
            payments.SelectMany(p => p.Purchases).ToArray(),
            [new ByeMoney.Application.Modules.Purchases.Orders.DTOs.OrderBuyer(batch.BuyerId.Value, batch.BuyerExternalUserId, "Buyer", null)],
            payments.SelectMany(p => p.PhysicalPurchases).ToArray(), []);
        var admin = ByeMoney.Application.Modules.Purchases.Orders.Services.OrderMapping.Build(snapshot, true);
        var customer = ByeMoney.Application.Modules.Purchases.Orders.Services.OrderMapping.Build(snapshot);
        admin.Should().HaveCount(3).And.OnlyContain(r => r.GatewayTopUps!.Single().Id == topUp.Id);
        admin.Select(r => (r.Details.OrderId, r.Details.FinancialStatus, r.Details.FinalAmountInNoor))
            .Should().BeEquivalentTo(customer.Select(r => (r.Details.OrderId, r.Details.FinancialStatus, r.Details.FinalAmountInNoor)));
        ByeMoney.Application.Modules.Purchases.Orders.Services.OrderPaging.Page(admin,
            new ByeMoney.Application.Modules.Purchases.Orders.DTOs.OrderFilter(), search: "123456789012")
            .Items.Should().HaveCount(3);
    }

    [Fact]
    public void ExceptionalCreditNeverTriggersPurchase()
    {
        var b = NewBatch();
        SetQuote(b);
        var funds = Funds(b, 160);
        var top = BatchSettlement.Apply(b, null, funds).Charge!;
        top.Reject("cancelled");
        top.RecordGatewayResult("evt", "SEP", GatewayResultKinds.Verified, "tx", "rrn", "0", 14385, 14385, DateTime.UtcNow);

        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var evidence = new FinancialReviewEvidence(Guid.NewGuid(), 1, today, true, DepositReference: "deposit", DepositDate: today,
            DepositAmountRial: 14385, Note: "Exceptional deposit", ManualRefundReference: null);
        top.ResolveManualReview(top.ReviewCaseId!, FinancialReviewOutcomeCodes.ConfirmedExceptional, "deposit", evidence,
            Guid.NewGuid(), "Admin").IsSuccess.Should().BeTrue();
        funds.Wallet.Wallet.ApplyCredit(105);
        BatchSettlement.Apply(b, top, funds).Payments.Should().BeNull();
        funds.Wallet.Wallet.TotalBalance.Should().Be(265);
        b.ReasonCode.Should().Be("TOPUP_EXCEPTIONAL");
        b.SyncStatus.Should().Be(CheckoutBatchSyncStatus.ReleasePending);
    }

    [Fact]
    public void RefundIsLimitedToThisShipmentAndWaitsForCommit()
    {
        var b = NewBatch();
        SetQuote(b);
        var funds = Funds(b, 165, 100);
        BatchSettlement.Apply(b, null, funds);
        var payments = BatchSettlement.Apply(b, null, funds).Payments!;
        var first = payments.Single(p => p.Order!.ShippingAmountInNoor > 0);
        var product = first.PhysicalPurchases.Single();
        var shipping = first.LedgerEntries.Where(x => x.ReferenceId == first.Order!.Id.ToString() && x.Amount < 0);
        var gift = -shipping.Where(x => x.BalanceType == LedgerBalanceType.Gift).Sum(x => x.Amount);
        var paid = new PaymentShares(10 - gift, gift);
        var cart = first.Order!;
        var target = new PhysicalCancellationTarget(product, product.Quantity);
        PhysicalCancellationPlanner.Plan(cart, [product], [target], paid).IsFailure.Should().BeTrue();
        cart.RecordSynchronization(true, null);
        var full = PhysicalCancellationPlanner.Plan(cart, [product], [target], paid).Value;
        full.ShippingRefund.Should().Be(paid);
        full.Lines.Single().Refund.Should().Be(new PaymentShares(product.RegularAmountInNoor!.Value, product.GiftAmountInNoor!.Value));
        var partial = PhysicalCancellationPlanner.Plan(cart, [product], [target with { Quantity = 1 }], paid).Value;
        partial.ShippingRefund.TotalInNoor.Should().Be(0);
        partial.Lines.Single().Refund.TotalInNoor.Should().Be(75);
    }

    [Fact]
    public void LateConfirmationLeavesCreditIntact()
    {
        var b = NewBatch();
        SetQuote(b);
        var funds = Funds(b, 160);
        var top = BatchSettlement.Apply(b, null, funds).Charge!;
        typeof(CheckoutBatch).GetProperty(nameof(CheckoutBatch.ExpiresAtUtc))!.SetValue(b, DateTime.UtcNow.AddMinutes(-1));
        top.ConfirmGateway("tx", "ref", "SEP").IsSuccess.Should().BeTrue();
        funds.Wallet.Wallet.ApplyCredit(105);
        BatchSettlement.Apply(b, top, funds).Payments.Should().BeNull();
        b.Status.Should().Be(CheckoutBatchStatus.Expired);
        funds.Wallet.Wallet.TotalBalance.Should().Be(265);
    }
}



