namespace ByeMoney.Application.Modules.Purchases.Reports;

/// <summary>
/// دادهٔ لجستیک یک سبد، یک‌بار. این مبالغ در سود و سهم پس از هدیه وارد نمی‌شوند.
/// </summary>
public readonly record struct PhysicalOrderLogistics(
    decimal ShippingChargedInNoor,
    decimal RefundedShippingInNoor,
    decimal? PackagingAmountInNoor,
    decimal? ActualCarrierCostIrr,
    string? AdminFreeReason);

/// <summary>
/// حاشیهٔ اقلام یک سفارش فیزیکی. <see cref="PhysicalOrderMarginFigures.OrderContributionAfterGiftInIrr"/>
/// سود خالص سفارش نیست؛ ارسال و هزینهٔ واقعی حمل در آن نیست.
/// </summary>
public readonly record struct PhysicalOrderMarginFigures(
    int ItemCount,
    int TotalNetQuantity,
    decimal NetItemsSalesInNoor,
    decimal? NetItemsSalesInIrr,
    decimal? TotalDiscountInNoor,
    decimal? NetItemDiscountInNoor,
    decimal? NetCouponDiscountInNoor,
    decimal? NetGiftConsumedInNoor,
    decimal? NetGiftConsumedInIrr,
    decimal? TotalCogsInIrr,
    decimal? ItemsProfitBeforeIncentivesInIrr,
    decimal? OrderContributionAfterGiftInIrr,
    decimal NetShippingRevenueInNoor,
    decimal? PackagingAmountInNoor,
    decimal? ActualCarrierCostIrr,
    bool HasPhysicalShipmentWithZeroShippingRevenue,
    bool IsAdminFreeOrder,
    string ProfitCompletenessStatus,
    IReadOnlyList<string> MissingComponents,
    decimal? ItemsProfitInNoor,
    IReadOnlyList<decimal> ReferenceRialPerNoorRates);

public static class PhysicalOrderMarginCalculator
{
    public static PhysicalOrderMarginFigures Aggregate(
        IReadOnlyList<PhysicalProductProfit> lines,
        PhysicalOrderLogistics logistics)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0)
        {
            throw new ArgumentException("An order margin requires at least one physical line.", nameof(lines));
        }

        var totalNetQuantity = 0;
        decimal netSalesInNoor = 0;
        foreach (var line in lines)
        {
            totalNetQuantity += line.NetQuantity;
            netSalesInNoor += line.NetSalesInNoor;
        }

        var netSalesIrr = SumOrNull(lines, line => line.NetSalesInIrr);
        var totalDiscount = SumOrNull(lines, line => line.TotalDiscountInNoor);
        var netItemDiscount = SumOrNull(lines, line => line.NetItemDiscountInNoor);
        var netCouponDiscount = SumOrNull(lines, line => line.NetCouponDiscountInNoor);
        var netGiftNoor = SumOrNull(lines, line => line.NetGiftConsumedInNoor);
        var netGiftIrr = SumOrNull(lines, line => line.NetGiftConsumedInIrr);
        var totalCogs = SumOrNull(lines, line => line.CogsInIrr);
        var itemsProfitInNoor = SumOrNull(lines, line => line.ProductProfitInNoor);
        decimal? itemsProfit = netSalesIrr is decimal sales && totalCogs is decimal cogs
            ? sales - cogs
            : null;
        decimal? contribution = itemsProfit is decimal profit && netGiftIrr is decimal giftIrr
            ? profit - giftIrr
            : null;

        return new PhysicalOrderMarginFigures(
            lines.Count,
            totalNetQuantity,
            netSalesInNoor,
            netSalesIrr,
            totalDiscount,
            netItemDiscount,
            netCouponDiscount,
            netGiftNoor,
            netGiftIrr,
            totalCogs,
            itemsProfit,
            contribution,
            logistics.ShippingChargedInNoor - logistics.RefundedShippingInNoor,
            logistics.PackagingAmountInNoor,
            logistics.ActualCarrierCostIrr,
            logistics.ShippingChargedInNoor == 0m,
            logistics.AdminFreeReason is not null,
            contribution is not null
                ? PhysicalProductProfitCalculator.CalculatedBeforeLogistics
                : PhysicalProductProfitCalculator.Incomplete,
            PhysicalProductProfitCalculator.UnionMissingComponents(lines.Select(line => line.MissingComponents)),
            itemsProfitInNoor,
            DistinctRates(lines));
    }

    private static IReadOnlyList<decimal> DistinctRates(IReadOnlyList<PhysicalProductProfit> lines)
    {
        var rates = new SortedSet<decimal>();
        foreach (var line in lines)
        {
            if (line.ReferenceRialPerNoor is > 0 and decimal rate)
            {
                rates.Add(rate);
            }
        }

        return rates.ToArray();
    }

    private static decimal? SumOrNull(
        IReadOnlyList<PhysicalProductProfit> lines,
        Func<PhysicalProductProfit, decimal?> selector)
    {
        decimal sum = 0;
        foreach (var line in lines)
        {
            if (selector(line) is not decimal value)
            {
                return null;
            }

            sum += value;
        }

        return sum;
    }
}
