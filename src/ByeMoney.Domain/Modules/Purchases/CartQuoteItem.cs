namespace ByeMoney.Domain.Modules.Purchases;

public sealed record CartQuoteItem(
    string ExternalItemId,
    string Title,
    decimal BasePriceInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal PriceInNoor,
    ProductItemType Type = ProductItemType.Course,
    string? ParentExternalId = null,
    int Quantity = 1,
    ParcelFacts? Parcel = null,
    /// <summary>هزینهٔ تأمین یک واحد کالا (نه کل ردیف)؛ null یعنی نامعلوم/ثبت‌نشده، 0 یعنی صفر واقعی.</summary>
    decimal? UnitSupplyCostAmount = null,
    string? UnitSupplyCostCurrency = null)
{
    public decimal LineTotalInNoor => Quantity * BasePriceInNoor;
}

