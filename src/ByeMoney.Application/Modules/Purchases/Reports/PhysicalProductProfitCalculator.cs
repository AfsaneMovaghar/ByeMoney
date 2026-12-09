namespace ByeMoney.Application.Modules.Purchases.Reports;

/// <summary>
/// سود خود کالای فیزیکی برای خریدهای جدید. ارسال، هزینه واقعی حمل و بسته‌بندی در این محاسبه نیستند.
/// null مالی صفر نمی‌شود. هزینه تأمین منفی مانند ناموجود به null امن برمی‌گردد.
/// </summary>
public static class PhysicalProductProfitCalculator
{
    public const string Calculated = "Calculated";
    public const string MissingSupplyCost = "MissingSupplyCost";
    public const string MissingReferenceRate = "MissingReferenceRate";
    public const string MissingSupplyCostAndReferenceRate = "MissingSupplyCostAndReferenceRate";

    public static PhysicalProductProfit Compute(
        int quantity,
        int cancelledQuantity,
        decimal paidAmountInNoor,
        decimal refundedRegularInNoor,
        decimal refundedGiftInNoor,
        decimal? unitSupplyCostAmount,
        decimal? referenceRialPerNoor)
    {
        var supplyCost = unitSupplyCostAmount is < 0 ? null : unitSupplyCostAmount;
        var netQuantity = quantity - cancelledQuantity;
        var netSalesInNoor = paidAmountInNoor - refundedRegularInNoor - refundedGiftInNoor;
        decimal? cogs = supplyCost is decimal cost ? netQuantity * cost : null;
        decimal? netSalesIrr = referenceRialPerNoor is decimal rate ? netSalesInNoor * rate : null;
        decimal? profit = cogs is decimal knownCogs && netSalesIrr is decimal knownSales
            ? knownSales - knownCogs
            : null;

        var status = (supplyCost, referenceRialPerNoor) switch
        {
            (null, null) => MissingSupplyCostAndReferenceRate,
            (null, _) => MissingSupplyCost,
            (_, null) => MissingReferenceRate,
            _ => Calculated
        };

        return new PhysicalProductProfit(netQuantity, netSalesInNoor, cogs, netSalesIrr, profit, status);
    }
}

public readonly record struct PhysicalProductProfit(
    int NetQuantity,
    decimal NetSalesInNoor,
    decimal? CogsInIrr,
    decimal? NetSalesInIrr,
    decimal? ProductProfitInIrr,
    string Status);
