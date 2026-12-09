using ByeMoney.Application.Modules.Purchases.Reports.DTOs;

namespace ByeMoney.Application.Modules.Purchases.Reports;

/// <summary>
/// یک ردیف فیزیکی که قبلاً با <see cref="PhysicalProductProfitCalculator"/> حساب شده است.
/// </summary>
public readonly record struct SalesProfitProductLine(
    string ExternalProductId,
    string ProductTitle,
    DateTime PurchasedAtUtc,
    PhysicalProductProfit Profit);

public static class SalesProfitSummaryAggregator
{
    public static SalesProfitSummaryReport Aggregate(
        DateTime fromUtc,
        DateTime toUtc,
        string scopeId,
        IReadOnlyList<PhysicalOrderMarginFigures> orders,
        IReadOnlyList<SalesProfitProductLine> lines)
    {
        ArgumentNullException.ThrowIfNull(orders);
        ArgumentNullException.ThrowIfNull(lines);

        var complete = new List<PhysicalOrderMarginFigures>();
        foreach (var order in orders)
        {
            if (order.ProfitCompletenessStatus == PhysicalProductProfitCalculator.CalculatedBeforeLogistics)
            {
                complete.Add(order);
            }
        }

        return new SalesProfitSummaryReport(
            fromUtc,
            toUtc,
            scopeId,
            orders.Count,
            complete.Count,
            orders.Count - complete.Count,
            SumOrders(complete, order => order.NetItemsSalesInNoor),
            SumOrders(complete, order => order.NetItemsSalesInIrr),
            SumOrders(complete, order => order.TotalCogsInIrr),
            SumOrders(complete, order => order.ItemsProfitBeforeIncentivesInIrr),
            SumOrders(complete, order => order.OrderContributionAfterGiftInIrr),
            SumShipping(orders),
            SumPackaging(orders),
            GroupProducts(lines));
    }

    private static decimal? SumOrders(
        IReadOnlyList<PhysicalOrderMarginFigures> complete,
        Func<PhysicalOrderMarginFigures, decimal?> selector)
    {
        if (complete.Count == 0)
        {
            return null;
        }

        decimal sum = 0;
        foreach (var order in complete)
        {
            if (selector(order) is not decimal value)
            {
                return null;
            }

            sum += value;
        }

        return sum;
    }

    private static decimal SumShipping(IReadOnlyList<PhysicalOrderMarginFigures> orders)
    {
        decimal sum = 0;
        foreach (var order in orders)
        {
            sum += order.NetShippingRevenueInNoor;
        }

        return sum;
    }

    private static decimal? SumPackaging(IReadOnlyList<PhysicalOrderMarginFigures> orders)
    {
        decimal sum = 0;
        foreach (var order in orders)
        {
            if (order.PackagingAmountInNoor is not decimal value)
            {
                return null;
            }

            sum += value;
        }

        return sum;
    }

    private static IReadOnlyList<SalesProfitProductSummaryItem> GroupProducts(
        IReadOnlyList<SalesProfitProductLine> lines)
    {
        var grouped = new Dictionary<string, ProductBucket>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var key = line.ExternalProductId ?? string.Empty;
            if (!grouped.TryGetValue(key, out var bucket))
            {
                bucket = new ProductBucket();
                grouped.Add(key, bucket);
            }

            bucket.Add(line);
        }

        var items = new List<SalesProfitProductSummaryItem>(grouped.Count);
        foreach (var pair in grouped)
        {
            items.Add(pair.Value.ToItem(pair.Key));
        }

        items.Sort(CompareProducts);
        return items;
    }

    private static int CompareProducts(SalesProfitProductSummaryItem left, SalesProfitProductSummaryItem right)
    {
        var leftHasProfit = left.ProfitBeforeGiftInIrr.HasValue;
        var rightHasProfit = right.ProfitBeforeGiftInIrr.HasValue;
        if (leftHasProfit != rightHasProfit)
        {
            return leftHasProfit ? -1 : 1;
        }

        if (left.ProfitBeforeGiftInIrr is decimal leftProfit && right.ProfitBeforeGiftInIrr is decimal rightProfit)
        {
            var byProfit = rightProfit.CompareTo(leftProfit);
            if (byProfit != 0)
            {
                return byProfit;
            }
        }

        var bySales = right.NetSalesInNoor.CompareTo(left.NetSalesInNoor);
        if (bySales != 0)
        {
            return bySales;
        }

        return string.Compare(left.ExternalProductId, right.ExternalProductId, StringComparison.Ordinal);
    }

    private sealed class ProductBucket
    {
        private int _netQuantity;
        private int _lineCount;
        private int _completeLineCount;
        private decimal _netSalesInNoor;
        private decimal _completeSalesInIrr;
        private decimal _completeCogs;
        private decimal _completeProfit;
        private string _title = string.Empty;
        private DateTime _titleAtUtc;

        public void Add(SalesProfitProductLine line)
        {
            _lineCount += 1;
            _netQuantity += line.Profit.NetQuantity;
            _netSalesInNoor += line.Profit.NetSalesInNoor;

            if (line.PurchasedAtUtc >= _titleAtUtc)
            {
                _titleAtUtc = line.PurchasedAtUtc;
                _title = line.ProductTitle ?? string.Empty;
            }

            if (line.Profit.ProductProfitInIrr is not decimal profit ||
                line.Profit.NetSalesInIrr is not decimal salesIrr ||
                line.Profit.CogsInIrr is not decimal cogs)
            {
                return;
            }

            _completeLineCount += 1;
            _completeSalesInIrr += salesIrr;
            _completeCogs += cogs;
            _completeProfit += profit;
        }

        public SalesProfitProductSummaryItem ToItem(string externalProductId)
        {
            var hasCompleteLine = _completeLineCount > 0;
            return new SalesProfitProductSummaryItem(
                externalProductId,
                _title,
                _netQuantity,
                _lineCount,
                _completeLineCount,
                _lineCount - _completeLineCount,
                _netSalesInNoor,
                hasCompleteLine ? _completeSalesInIrr : null,
                hasCompleteLine ? _completeCogs : null,
                hasCompleteLine ? _completeProfit : null);
        }
    }
}
