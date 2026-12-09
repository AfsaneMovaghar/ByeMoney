namespace ByeMoney.Application.Modules.Purchases.Reports;

/// <summary>
/// سود خود کالای فیزیکی برای خریدهای جدید. ارسال، هزینه واقعی حمل و بسته‌بندی در این محاسبه نیستند.
/// null مالی صفر نمی‌شود. هزینه تأمین منفی مانند ناموجود به null امن برمی‌گردد.
/// تخفیف از مبلغ پرداخت‌شده دوباره کسر نمی‌شود. نور هدیه فقط در سهم پس از مشوق کم می‌شود، نه دوباره از فروش خالص.
/// </summary>
public static class PhysicalProductProfitCalculator
{
    public const string Calculated = "Calculated";
    public const string MissingSupplyCost = "MissingSupplyCost";
    public const string MissingReferenceRate = "MissingReferenceRate";
    public const string MissingSupplyCostAndReferenceRate = "MissingSupplyCostAndReferenceRate";

    public const string CalculatedBeforeLogistics = "CalculatedBeforeLogistics";
    public const string Incomplete = "Incomplete";

    public const string SupplyCostComponent = "SupplyCost";
    public const string ReferenceRateComponent = "ReferenceRate";
    public const string GiftAllocationComponent = "GiftAllocation";

    public static PhysicalProductProfit Compute(
        int quantity,
        int cancelledQuantity,
        decimal paidAmountInNoor,
        decimal refundedRegularInNoor,
        decimal refundedGiftInNoor,
        decimal? unitSupplyCostAmount,
        decimal? referenceRialPerNoor,
        decimal? giftAmountInNoor = null,
        decimal? itemDiscountInNoor = null,
        decimal? couponDiscountInNoor = null)
    {
        var supplyCost = unitSupplyCostAmount is < 0 ? null : unitSupplyCostAmount;
        var netQuantity = quantity - cancelledQuantity;
        var netSalesInNoor = paidAmountInNoor - refundedRegularInNoor - refundedGiftInNoor;
        decimal? cogs = supplyCost is decimal cost ? netQuantity * cost : null;
        decimal? netSalesIrr = referenceRialPerNoor is decimal rate ? netSalesInNoor * rate : null;
        decimal? profit = cogs is decimal knownCogs && netSalesIrr is decimal knownSales
            ? knownSales - knownCogs
            : null;

        decimal? totalDiscount = itemDiscountInNoor is decimal itemDiscount && couponDiscountInNoor is decimal couponDiscount
            ? itemDiscount + couponDiscount
            : null;
        decimal? netGiftNoor = giftAmountInNoor is decimal gift ? gift - refundedGiftInNoor : null;
        decimal? netGiftIrr = netGiftNoor is decimal knownGift && referenceRialPerNoor is decimal giftRate
            ? knownGift * giftRate
            : null;
        decimal? contribution = profit is decimal knownProfit && netGiftIrr is decimal knownGiftIrr
            ? knownProfit - knownGiftIrr
            : null;

        var status = (supplyCost, referenceRialPerNoor) switch
        {
            (null, null) => MissingSupplyCostAndReferenceRate,
            (null, _) => MissingSupplyCost,
            (_, null) => MissingReferenceRate,
            _ => Calculated
        };

        var completeness = profit is not null && contribution is not null
            ? CalculatedBeforeLogistics
            : Incomplete;

        return new PhysicalProductProfit(
            netQuantity,
            netSalesInNoor,
            cogs,
            netSalesIrr,
            profit,
            status,
            totalDiscount,
            netGiftNoor,
            netGiftIrr,
            contribution,
            completeness,
            MissingComponents(supplyCost is null, referenceRialPerNoor is null, giftAmountInNoor is null));
    }

    public static IReadOnlyList<string> UnionMissingComponents(IEnumerable<IReadOnlyList<string>> groups)
    {
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in groups)
        {
            foreach (var name in group)
            {
                if (name is SupplyCostComponent or ReferenceRateComponent or GiftAllocationComponent)
                {
                    found.Add(name);
                }
            }
        }

        if (found.Count == 0)
        {
            return Array.Empty<string>();
        }

        var ordered = new List<string>(3);
        if (found.Contains(SupplyCostComponent))
        {
            ordered.Add(SupplyCostComponent);
        }

        if (found.Contains(ReferenceRateComponent))
        {
            ordered.Add(ReferenceRateComponent);
        }

        if (found.Contains(GiftAllocationComponent))
        {
            ordered.Add(GiftAllocationComponent);
        }

        return ordered;
    }

    private static IReadOnlyList<string> MissingComponents(bool missingSupply, bool missingRate, bool missingGift)
    {
        if (!missingSupply && !missingRate && !missingGift)
        {
            return Array.Empty<string>();
        }

        var items = new List<string>(3);
        if (missingSupply)
        {
            items.Add(SupplyCostComponent);
        }

        if (missingRate)
        {
            items.Add(ReferenceRateComponent);
        }

        if (missingGift)
        {
            items.Add(GiftAllocationComponent);
        }

        return items;
    }
}

public readonly record struct PhysicalProductProfit(
    int NetQuantity,
    decimal NetSalesInNoor,
    decimal? CogsInIrr,
    decimal? NetSalesInIrr,
    decimal? ProductProfitInIrr,
    string Status,
    decimal? TotalDiscountInNoor,
    decimal? NetGiftConsumedInNoor,
    decimal? NetGiftConsumedInIrr,
    decimal? ItemContributionAfterGiftInIrr,
    string ProfitCompletenessStatus,
    IReadOnlyList<string> MissingComponents);
