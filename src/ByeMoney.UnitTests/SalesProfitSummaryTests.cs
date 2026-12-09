using ByeMoney.Application.Modules.Purchases.Queries.GetSalesProfitSummary;
using ByeMoney.Application.Modules.Purchases.Reports;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Domain.Modules.Wallet;
using FluentAssertions;

namespace ByeMoney.UnitTests;

public class SalesProfitSummaryTests
{
    private static readonly DateTime FromUtc = new(2026, 11, 22, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime ToUtc = new(2026, 12, 22, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Summary_SumsCompleteOrders_KeepsShippingOutOfProfit_AndKeepsLossNegative()
    {
        var gain = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 1000m, 10000m, 2m, 0m, 0m);
        var loss = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 200000m, 10000m, 0m, 0m, 0m);
        var gainOrder = Order(40m, 5m, 8m, gain);
        var lossOrder = Order(3m, 0m, 1m, loss);

        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [gainOrder, lossOrder],
            [
                new SalesProfitProductLine("book", "کتاب", FromUtc, gain),
                new SalesProfitProductLine("pen", "خودکار", FromUtc, loss)
            ]);

        gain.ProductProfitInIrr.Should().Be(99_000m);
        gain.ItemContributionAfterGiftInIrr.Should().Be(79_000m);
        loss.ProductProfitInIrr.Should().Be(-100_000m);

        report.OrderCount.Should().Be(2);
        report.CompleteOrderCount.Should().Be(2);
        report.IncompleteOrderCount.Should().Be(0);
        report.NetItemsSalesInNoor.Should().Be(20m);
        report.NetItemsSalesInIrr.Should().Be(200_000m);
        report.TotalCogsInIrr.Should().Be(201_000m);
        report.ItemsProfitBeforeGiftInIrr.Should().Be(-1_000m);
        report.ContributionAfterGiftInIrr.Should().Be(-21_000m);
        report.ContributionAfterGiftInIrr.Should().NotBe(
            report.ItemsProfitBeforeGiftInIrr + gainOrder.NetShippingRevenueInNoor + lossOrder.NetShippingRevenueInNoor);
        report.NetShippingRevenueInNoor.Should().Be(38m);
        report.PackagingReceivedInNoor.Should().Be(9m);
        report.Products.Select(item => item.ExternalProductId).Should().Equal("book", "pen");
        report.Products[0].ProfitBeforeGiftInIrr.Should().Be(99_000m);
        report.Products[1].ProfitBeforeGiftInIrr.Should().Be(-100_000m);
    }

    [Fact]
    public void Summary_ExcludesIncompleteOrdersFromMoney_AndDoesNotZeroThem()
    {
        var complete = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 1000m, 10000m, 0m, 0m, 0m);
        var incomplete = PhysicalProductProfitCalculator.Compute(1, 0, 999m, 0m, 0m, null, 10000m, 0m, 0m, 0m);
        var completeOrder = Order(4m, 0m, 2m, complete);
        var incompleteOrder = Order(7m, 0m, null, incomplete);

        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [completeOrder, incompleteOrder],
            [
                new SalesProfitProductLine("book", "کتاب", FromUtc, complete),
                new SalesProfitProductLine("book", "کتاب ویرایش‌شده", FromUtc.AddDays(1), incomplete)
            ]);

        report.OrderCount.Should().Be(2);
        report.CompleteOrderCount.Should().Be(1);
        report.IncompleteOrderCount.Should().Be(1);
        report.NetItemsSalesInNoor.Should().Be(10m);
        report.ItemsProfitBeforeGiftInIrr.Should().Be(complete.ProductProfitInIrr);
        report.ContributionAfterGiftInIrr.Should().Be(complete.ItemContributionAfterGiftInIrr);
        report.NetShippingRevenueInNoor.Should().Be(11m);
        report.PackagingReceivedInNoor.Should().BeNull();

        var book = report.Products.Should().ContainSingle().Subject;
        book.ProductTitle.Should().Be("کتاب ویرایش‌شده");
        book.NetQuantity.Should().Be(2);
        book.NetSalesInNoor.Should().Be(1009m);
        book.LineCount.Should().Be(2);
        book.CompleteLineCount.Should().Be(1);
        book.IncompleteLineCount.Should().Be(1);
        book.ProfitBeforeGiftInIrr.Should().Be(complete.ProductProfitInIrr);
        book.NetSalesInIrr.Should().Be(complete.NetSalesInIrr);
        book.CogsInIrr.Should().Be(complete.CogsInIrr);
    }

    [Fact]
    public void Summary_WithNoCompleteOrder_LeavesMoneyNull_AndStillReportsReceivedLogistics()
    {
        var incomplete = PhysicalProductProfitCalculator.Compute(1, 0, 25m, 0m, 0m, null, null);
        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [Order(12m, 2m, 3m, incomplete)],
            [new SalesProfitProductLine("legacy", "قدیمی", FromUtc, incomplete)]);

        report.CompleteOrderCount.Should().Be(0);
        report.NetItemsSalesInNoor.Should().BeNull();
        report.NetItemsSalesInIrr.Should().BeNull();
        report.TotalCogsInIrr.Should().BeNull();
        report.ItemsProfitBeforeGiftInIrr.Should().BeNull();
        report.ContributionAfterGiftInIrr.Should().BeNull();
        report.NetShippingRevenueInNoor.Should().Be(10m);
        report.PackagingReceivedInNoor.Should().Be(3m);
        report.Products.Single().ProfitBeforeGiftInIrr.Should().BeNull();
        report.Products.Single().NetSalesInNoor.Should().Be(25m);
    }

    [Fact]
    public void Summary_EmptyRange_IsZeroCounts_NullMoney_AndZeroLogistics()
    {
        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc, ToUtc, FinancialScope.TarheElahi, [], []);

        report.OrderCount.Should().Be(0);
        report.CompleteOrderCount.Should().Be(0);
        report.IncompleteOrderCount.Should().Be(0);
        report.NetItemsSalesInNoor.Should().BeNull();
        report.ItemsProfitBeforeGiftInIrr.Should().BeNull();
        report.ContributionAfterGiftInIrr.Should().BeNull();
        report.NetShippingRevenueInNoor.Should().Be(0m);
        report.PackagingReceivedInNoor.Should().Be(0m);
        report.Products.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSalesProfitSummaryQueryValidator_RequiresABoundedRange()
    {
        var validator = new GetSalesProfitSummaryQueryValidator();
        var valid = new SalesProfitSummaryFilter(FromUtc, ToUtc);
        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(valid))).IsValid.Should().BeTrue();
        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(
            valid with { ScopeId = "  " }))).IsValid.Should().BeTrue();
        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(
            valid with { ScopeId = FinancialScope.BuyMoney }))).IsValid.Should().BeTrue();

        var missing = await validator.ValidateAsync(new GetSalesProfitSummaryQuery(new SalesProfitSummaryFilter(
            default, default)));
        missing.IsValid.Should().BeFalse();
        missing.Errors.Should().ContainSingle();

        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(
            valid with { ToUtc = FromUtc }))).IsValid.Should().BeFalse();
        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(
            valid with { ToUtc = FromUtc.AddDays(SalesProfitSummaryLimits.MaxRangeDays + 1) }))).IsValid.Should().BeFalse();
        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(
            valid with { ToUtc = FromUtc.AddDays(SalesProfitSummaryLimits.MaxRangeDays) }))).IsValid.Should().BeTrue();
        (await validator.ValidateAsync(new GetSalesProfitSummaryQuery(
            valid with { ScopeId = "OTHER" }))).IsValid.Should().BeFalse();
    }

    private static PhysicalOrderMarginFigures Order(
        decimal shippingCharged,
        decimal shippingRefunded,
        decimal? packaging,
        params PhysicalProductProfit[] lines) =>
        PhysicalOrderMarginCalculator.Aggregate(
            lines,
            new PhysicalOrderLogistics(shippingCharged, shippingRefunded, packaging, null, null));
}
