using ByeMoney.Application.Modules.Purchases.Queries.GetProductSalesLinesReport;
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
        report.ExcludedOrdersNetSalesInNoor.Should().Be(0m);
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
        report.ExcludedOrdersNetSalesInNoor.Should().Be(999m);
        report.NetItemsSalesInNoor.Should().Be(10m);
        report.ItemsProfitBeforeGiftInIrr.Should().Be(complete.ProductProfitInIrr);
        report.ContributionAfterGiftInIrr.Should().Be(complete.ItemContributionAfterGiftInIrr);
        report.NetShippingRevenueInNoor.Should().Be(11m);
        report.PackagingReceivedInNoor.Should().Be(2m);
        report.PackagingUnrecordedOrderCount.Should().Be(1);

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
        report.IncompleteOrderCount.Should().Be(1);
        report.ExcludedOrdersNetSalesInNoor.Should().Be(25m);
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
        report.ExcludedOrdersNetSalesInNoor.Should().Be(0m);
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

    [Fact]
    public async Task GetProductSalesLinesReportQueryValidator_LimitsSearchLength()
    {
        var validator = new GetProductSalesLinesReportQueryValidator();
        var valid = new ProductSalesLinesFilter(FromUtc, ToUtc, Search: new string('a', 200));
        (await validator.ValidateAsync(new GetProductSalesLinesReportQuery(valid))).IsValid.Should().BeTrue();

        var tooLong = new ProductSalesLinesFilter(FromUtc, ToUtc, Search: new string('a', 201));
        (await validator.ValidateAsync(new GetProductSalesLinesReportQuery(tooLong))).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Summary_SplitsCatalogDiscountFromCouponAndGift_AndNetsCancellation()
    {
        var partial = PhysicalProductProfitCalculator.Compute(
            2, 1, 80m, 40m, 0m, 1000m, 10m, giftAmountInNoor: 6m, itemDiscountInNoor: 10m, couponDiscountInNoor: 4m);
        partial.NetQuantity.Should().Be(1);
        partial.NetSalesInNoor.Should().Be(40m);
        partial.CogsInIrr.Should().Be(1000m);
        partial.NetItemDiscountInNoor.Should().Be(5m);
        partial.NetCouponDiscountInNoor.Should().Be(2m);
        partial.NetGiftConsumedInNoor.Should().Be(6m);
        partial.ProductProfitInIrr.Should().Be(40m * 10m - 1000m);

        var full = PhysicalProductProfitCalculator.Compute(
            2, 2, 80m, 80m, 0m, 1000m, 10m, giftAmountInNoor: 0m, itemDiscountInNoor: 10m, couponDiscountInNoor: 4m);
        full.NetQuantity.Should().Be(0);
        full.NetSalesInNoor.Should().Be(0m);
        full.CogsInIrr.Should().Be(0m);
        full.NetItemDiscountInNoor.Should().Be(0m);
        full.NetCouponDiscountInNoor.Should().Be(0m);
        full.ProductProfitInIrr.Should().Be(0m);

        var missingRate = PhysicalProductProfitCalculator.Compute(
            1, 0, 10m, 0m, 0m, 100m, null, giftAmountInNoor: 0m, itemDiscountInNoor: 5m, couponDiscountInNoor: 3m);
        missingRate.NetSalesInIrr.Should().BeNull();
        missingRate.ProductProfitInIrr.Should().BeNull();
        missingRate.NetItemDiscountInNoor.Should().Be(5m);
        missingRate.NetCouponDiscountInNoor.Should().Be(3m);

        var order = Order(4m, 1m, null, partial);
        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [order],
            [new SalesProfitProductLine("book", "کتاب", FromUtc, partial)]);

        report.TotalItemDiscountInNoor.Should().Be(5m);
        report.TotalCouponDiscountInNoor.Should().Be(2m);
        report.NetGiftConsumedInNoor.Should().Be(6m);
        report.PackagingReceivedInNoor.Should().Be(0m);
        report.PackagingUnrecordedOrderCount.Should().Be(1);
        report.Products.Single().NetItemDiscountInNoor.Should().Be(5m);
        order.NetCouponDiscountInNoor.Should().Be(2m);
        order.NetItemDiscountInNoor.Should().Be(5m);
    }

    [Fact]
    public void Summary_ConvertsEachPurchaseCostWithThatPurchasesRate()
    {
        var lowRate = PhysicalProductProfitCalculator.Compute(
            1, 0, 10m, 0m, 0m, 1000m, 100m, giftAmountInNoor: 0m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        var highRate = PhysicalProductProfitCalculator.Compute(
            1, 0, 10m, 0m, 0m, 1000m, 200m, giftAmountInNoor: 0m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        lowRate.ProductProfitInNoor.Should().Be(0m);
        highRate.ProductProfitInNoor.Should().Be(5m);

        var lowOrder = Order(0m, 0m, 0m, lowRate);
        var highOrder = Order(0m, 0m, 0m, highRate);
        lowOrder.ItemsProfitInNoor.Should().Be(0m);
        lowOrder.ReferenceRialPerNoorRates.Should().Equal(100m);
        highOrder.ReferenceRialPerNoorRates.Should().Equal(200m);

        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [lowOrder, highOrder],
            [
                new SalesProfitProductLine("book", "کتاب", FromUtc, lowRate),
                new SalesProfitProductLine("book", "کتاب", FromUtc.AddMinutes(1), highRate),
            ]);

        report.ItemsProfitInNoor.Should().Be(5m);
        report.Products.Single().ProfitInNoor.Should().Be(5m);
        report.Products.Single().ReferenceRialPerNoorRates.Should().Equal(100m, 200m);
    }

    [Fact]
    public void GrossProfit_RemovesGiftFromRevenue_AndStaysNegativeWhenGiftCoversTheSale()
    {
        var partialGift = PhysicalProductProfitCalculator.Compute(
            1, 0, 10m, 0m, 0m, 1000m, 10000m, giftAmountInNoor: 4m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        partialGift.NetSalesInNoor.Should().Be(10m);
        partialGift.NetGiftConsumedInNoor.Should().Be(4m);
        partialGift.ProductProfitInIrr.Should().Be(99_000m);
        partialGift.ProductProfitInNoor.Should().Be(5.9m);

        var fullyGifted = PhysicalProductProfitCalculator.Compute(
            1, 0, 10m, 0m, 0m, 1000m, 10000m, giftAmountInNoor: 10m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        fullyGifted.NetGiftConsumedInNoor.Should().Be(10m);
        fullyGifted.ProductProfitInNoor.Should().Be(-0.1m);

        var order = Order(40m, 5m, 1m, partialGift, fullyGifted);
        order.NetGiftConsumedInNoor.Should().Be(14m);
        order.ItemsProfitInNoor.Should().Be(5.8m);
        order.NetShippingRevenueInNoor.Should().Be(35m);
        order.PackagingAmountInNoor.Should().Be(1m);
    }

    [Fact]
    public void GrossProfit_NetsRemainingQuantity_AndRefundedRegularAndGiftShares()
    {
        var line = PhysicalProductProfitCalculator.Compute(
            2, 1, 80m, 30m, 10m, 1000m, 10m, giftAmountInNoor: 20m, itemDiscountInNoor: 10m, couponDiscountInNoor: 4m);

        line.NetQuantity.Should().Be(1);
        line.NetSalesInNoor.Should().Be(40m);
        line.NetGiftConsumedInNoor.Should().Be(10m);
        line.CogsInIrr.Should().Be(1000m);
        line.NetItemDiscountInNoor.Should().Be(5m);
        line.NetCouponDiscountInNoor.Should().Be(2m);
        line.ProductProfitInNoor.Should().Be(-70m);
        line.ProductProfitInIrr.Should().Be(40m * 10m - 1000m);
    }

    [Fact]
    public void Summary_ReportsOrdersExcludedForMissingCostRateOrGiftSplit()
    {
        var ready = PhysicalProductProfitCalculator.Compute(
            1, 0, 10m, 0m, 0m, 1000m, 10000m, giftAmountInNoor: 0m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        var missingCost = PhysicalProductProfitCalculator.Compute(
            1, 0, 40m, 0m, 0m, null, 10000m, giftAmountInNoor: 0m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        var missingRate = PhysicalProductProfitCalculator.Compute(
            1, 0, 25m, 0m, 0m, 100m, null, giftAmountInNoor: 0m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        var missingGift = PhysicalProductProfitCalculator.Compute(
            1, 0, 15m, 0m, 0m, 100m, 10m, giftAmountInNoor: null, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);

        missingCost.ProductProfitInNoor.Should().BeNull();
        missingRate.ProductProfitInNoor.Should().BeNull();
        missingGift.ProductProfitInNoor.Should().BeNull();
        missingGift.ProductProfitInIrr.Should().Be(50m);

        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [
                Order(3m, 0m, 1m, ready),
                Order(0m, 0m, 0m, missingCost),
                Order(0m, 0m, 0m, missingRate),
                Order(0m, 0m, 0m, missingGift)
            ],
            [
                new SalesProfitProductLine("ready", "کامل", FromUtc, ready),
                new SalesProfitProductLine("cost", "بی‌قیمت", FromUtc, missingCost),
                new SalesProfitProductLine("rate", "بی‌نرخ", FromUtc, missingRate),
                new SalesProfitProductLine("gift", "بی‌سهم", FromUtc, missingGift)
            ]);

        report.OrderCount.Should().Be(4);
        report.CompleteOrderCount.Should().Be(1);
        report.IncompleteOrderCount.Should().Be(3);
        report.ExcludedOrdersNetSalesInNoor.Should().Be(80m);
        report.NetItemsSalesInNoor.Should().Be(10m);
        report.NetGiftConsumedInNoor.Should().Be(0m);
        report.ItemsProfitInNoor.Should().Be(9.9m);
        report.ItemsProfitInNoor.Should().Be(ready.ProductProfitInNoor);
        report.NetShippingRevenueInNoor.Should().Be(3m);
        report.Products.Single(item => item.ExternalProductId == "gift").NetSalesInNoor.Should().Be(15m);
        report.Products.Single(item => item.ExternalProductId == "gift").CogsInIrr.Should().BeNull();
        report.Products.Single(item => item.ExternalProductId == "gift").ProfitInNoor.Should().BeNull();
        report.Products.Single(item => item.ExternalProductId == "ready").ProfitInNoor.Should().Be(9.9m);
    }

    [Fact]
    public void Summary_PreservesExternalParentId_ForVariantsAndNullForStandalone()
    {
        var profit1 = PhysicalProductProfitCalculator.Compute(1, 0, 100m, 0m, 0m, 500000m, 10000m, 0m, 0m, 0m);
        var profit2 = PhysicalProductProfitCalculator.Compute(1, 0, 200m, 0m, 0m, 900000m, 10000m, 0m, 0m, 0m);
        var profitStandalone = PhysicalProductProfitCalculator.Compute(1, 0, 50m, 0m, 0m, 200000m, 10000m, 0m, 0m, 0m);

        var report = SalesProfitSummaryAggregator.Aggregate(
            FromUtc,
            ToUtc,
            FinancialScope.TarheElahi,
            [Order(0m, 0m, 0m, profit1, profit2, profitStandalone)],
            [
                new SalesProfitProductLine("cheese-1kg", "پنیر ۱ کیلویی", FromUtc, profit1, "parent-cheese"),
                new SalesProfitProductLine("cheese-2kg", "پنیر ۲ کیلویی", FromUtc.AddMinutes(1), profit2, "parent-cheese"),
                new SalesProfitProductLine("butter", "کره", FromUtc.AddMinutes(2), profitStandalone, null)
            ]);

        report.Products.Single(p => p.ExternalProductId == "cheese-1kg").ExternalParentId.Should().Be("parent-cheese");
        report.Products.Single(p => p.ExternalProductId == "cheese-2kg").ExternalParentId.Should().Be("parent-cheese");
        report.Products.Single(p => p.ExternalProductId == "butter").ExternalParentId.Should().BeNull();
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
