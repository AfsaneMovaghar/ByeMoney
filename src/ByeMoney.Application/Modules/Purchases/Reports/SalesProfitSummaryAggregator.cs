using ByeMoney.Application.Modules.Purchases.Reports.DTOs;

namespace ByeMoney.Application.Modules.Purchases.Reports;

/// <summary>
/// یک ردیف فیزیکی که قبلاً با <see cref="PhysicalProductProfitCalculator"/> حساب شده است.
/// </summary>
public readonly record struct SalesProfitProductLine(
    string ExternalProductId,
    string ProductTitle,
    DateTime PurchasedAtUtc,
    PhysicalProductProfit Profit,
    string? ExternalParentId = null);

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

        var packaging = SumPackaging(orders);
        return new SalesProfitSummaryReport(
            fromUtc,
            toUtc,
            scopeId,
            orders.Count,
            complete.Count,
            orders.Count - complete.Count,
            SumExcludedSales(orders),
            SumOrders(complete, order => order.NetItemsSalesInNoor),
            SumOrders(complete, order => order.NetItemsSalesInIrr),
            SumOrders(complete, order => order.TotalCogsInIrr),
            SumOrders(complete, order => order.ItemsProfitBeforeIncentivesInIrr),
            SumOrders(complete, order => order.OrderContributionAfterGiftInIrr),
            SumOrders(complete, order => order.NetItemDiscountInNoor),
            SumOrders(complete, order => order.NetCouponDiscountInNoor),
            SumOrders(complete, order => order.NetGiftConsumedInNoor),
            SumOrders(complete, order => order.NetGiftConsumedInIrr),
            SumShipping(orders),
            packaging.Sum,
            packaging.UnrecordedCount,
            SumOrders(complete, order => order.ItemsProfitInNoor),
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

    private static decimal SumExcludedSales(IReadOnlyList<PhysicalOrderMarginFigures> orders)
    {
        decimal sum = 0;
        foreach (var order in orders)
        {
            if (order.ProfitCompletenessStatus != PhysicalProductProfitCalculator.CalculatedBeforeLogistics)
            {
                sum += order.NetItemsSalesInNoor;
            }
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

    private static (decimal Sum, int UnrecordedCount) SumPackaging(IReadOnlyList<PhysicalOrderMarginFigures> orders)
    {
        decimal sum = 0;
        var unrecorded = 0;
        foreach (var order in orders)
        {
            if (order.PackagingAmountInNoor is not decimal value)
            {
                unrecorded++;
                continue;
            }

            sum += value;
        }

        return (sum, unrecorded);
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
        private decimal _itemDiscount;
        private bool _itemDiscountComplete = true;
        private decimal _profitInNoor;
        private bool _profitInNoorComplete;
        private readonly SortedSet<decimal> _rates = new();
        private string _title = string.Empty;
        private DateTime _titleAtUtc;
        private string? _externalParentId;

        public void Add(SalesProfitProductLine line)
        {
            _lineCount += 1;
            _netQuantity += line.Profit.NetQuantity;
            _netSalesInNoor += line.Profit.NetSalesInNoor;
            if (line.Profit.NetItemDiscountInNoor is not decimal itemDiscount)
            {
                _itemDiscountComplete = false;
            }
            else
            {
                _itemDiscount += itemDiscount;
            }

            if (line.Profit.ReferenceRialPerNoor is > 0 and decimal rate)
            {
                _rates.Add(rate);
            }

            if (line.PurchasedAtUtc >= _titleAtUtc)
            {
                _titleAtUtc = line.PurchasedAtUtc;
                _title = line.ProductTitle ?? string.Empty;
                _externalParentId = line.ExternalParentId ?? _externalParentId;
            }
            else if (_externalParentId is null && line.ExternalParentId is not null)
            {
                _externalParentId = line.ExternalParentId;
            }

            if (line.Profit.ProductProfitInNoor is not decimal profitNoor ||
                line.Profit.ProductProfitInIrr is not decimal profit ||
                line.Profit.NetSalesInIrr is not decimal salesIrr ||
                line.Profit.CogsInIrr is not decimal cogs)
            {
                return;
            }

            _completeLineCount += 1;
            _completeSalesInIrr += salesIrr;
            _completeCogs += cogs;
            _completeProfit += profit;
            _profitInNoorComplete = true;
            _profitInNoor += profitNoor;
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
                hasCompleteLine ? _completeProfit : null,
                _itemDiscountComplete ? _itemDiscount : null,
                _profitInNoorComplete ? _profitInNoor : null,
                _rates.ToArray(),
                _externalParentId);
        }
    }
}
