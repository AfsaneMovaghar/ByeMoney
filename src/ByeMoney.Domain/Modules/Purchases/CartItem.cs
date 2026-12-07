namespace ByeMoney.Domain.Modules.Purchases;

public sealed record CartItem(
    string ExternalItemId,
    string Title,
    decimal PriceInNoor,
    decimal AllocatedAmountInNoor,
    ProductItemType ItemType = ProductItemType.Course,
    string? ParentExternalId = null,
    int Quantity = 1,
    decimal ItemDiscountInNoor = 0m,
    decimal CouponDiscountInNoor = 0m,
    /// <summary>هزینهٔ تأمین یک واحد کالا (نه کل ردیف)؛ null یعنی نامعلوم/ثبت‌نشده، 0 یعنی صفر واقعی.</summary>
    decimal? UnitSupplyCostAmount = null,
    string? UnitSupplyCostCurrency = null)
{
    /// <summary>عوامل مرسولهٔ فریزشدهٔ همین قلم؛ برای دوره/فصل و دادهٔ ناقص null است.</summary>
    public ParcelFacts? Parcel { get; init; }

    public decimal LineTotalInNoor => Quantity * PriceInNoor;
}
