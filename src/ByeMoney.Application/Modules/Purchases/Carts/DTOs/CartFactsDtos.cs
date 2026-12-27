using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Carts.DTOs;

/// <summary>
/// مقادیر ثابت قرارداد I19 برای دریافت اطلاعات خام سبد از Strapi.
/// </summary>
public static class CartFactsContracts
{
    public const string SingleContractVersion = "facts-v1";
    public const string BatchContractVersion = "batch-facts-v1";
    public const string DigitalGroupKey = "digital";
    public const string OriginGroupKeyPrefix = "origin:";
    public const string RouteCart = "Cart";
    public const string RouteBatch = "Batch";
    public const string StateReserved = "reserved";
    public const string StateCommitted = "committed";

    public static string OriginGroupKey(string shippingOriginId) =>
        $"{OriginGroupKeyPrefix}{shippingOriginId}";
}

public sealed record CartFactsPreviewRequest(
    string BuyerExternalUserId,
    IReadOnlyList<CartItemInput> Items,
    string? CouponCode = null);

public sealed record CartFactsPrepareRequest(
    Guid CartId,
    string BuyerExternalUserId,
    IReadOnlyList<CartItemInput> Items,
    string? CouponCode = null,
    DateTime? ExpiresAtUtc = null);

public sealed record BatchCartFactsPrepareRequest(
    Guid ReservationSetId,
    string BuyerExternalUserId,
    IReadOnlyList<CartItemInput> Items,
    string? CouponCode,
    DateTime ExpiresAtUtc);

/// <summary>
/// مشخصات خام مرسوله در قرارداد I19 (بدون <c>declaredValueIrr</c>).
/// وزن مربوط به کل ردیف با لحاظ تعداد است.
/// </summary>
public sealed record CartFactsParcel(
    int WeightGrams,
    int LengthCm,
    int WidthCm,
    int HeightCm,
    bool IsFragile,
    int BoxTypeId);

/// <summary>
/// یک قلم خام در پاسخ I19؛ قیمت پایه برای واحد و تخفیف‌ها/خالص برای کل ردیف هستند.
/// </summary>
public sealed record CartFactsLine(
    ProductItemType Type,
    string ExternalId,
    string? ParentExternalId,
    string Title,
    int Quantity,
    decimal BasePriceInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal NetAmountInNoor,
    decimal? UnitSupplyCostAmount = null,
    string? UnitSupplyCostCurrency = null,
    CartFactsParcel? Parcel = null);

/// <summary>
/// جمع خام اقلام و تخفیف‌ها در قرارداد I19 (فاقد هزینهٔ ارسال).
/// </summary>
public sealed record CartFactsGoodsTotals(
    decimal OriginalTotalInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal GoodsSubtotalAfterItemDiscountInNoor,
    decimal NetTotalInNoor);

/// <summary>
/// گروه مستقل اقلام (یک مبدأ فیزیکی یا گروه دیجیتال) در پیش‌نمایش و آماده‌سازی گروهی I19.
/// </summary>
public sealed record CartFactsGroup(
    string GroupKey,
    Guid? ReservationId,
    string? ShippingOriginId,
    string? ShippingOriginLabel,
    IReadOnlyList<CartFactsLine> Items,
    CartFactsGoodsTotals Totals);

public sealed record CartFactsPreviewResponse(
    string ContractVersion,
    string Route,
    string? CouponCode,
    string? AddressVersion,
    ShippingAddress? AddressSnapshot,
    string? DestinationCityCode,
    IReadOnlyList<CartFactsGroup> Groups,
    CartFactsGoodsTotals Totals);

public sealed record CartFactsPrepareResponse(
    string ContractVersion,
    Guid CartId,
    Guid ReservationId,
    string BuyerExternalUserId,
    string State,
    DateTime ExpiresAtUtc,
    string? CouponCode,
    string? AddressVersion,
    ShippingAddress? AddressSnapshot,
    string? DestinationCityCode,
    string? ShippingOriginId,
    string? ShippingOriginLabel,
    IReadOnlyList<CartFactsLine> Items,
    CartFactsGoodsTotals Totals);

public sealed record BatchCartFactsPrepareResponse(
    string ContractVersion,
    Guid ReservationSetId,
    string BuyerExternalUserId,
    string State,
    Guid QuoteVersion,
    DateTime ExpiresAtUtc,
    string? CouponCode,
    string? AddressVersion,
    ShippingAddress? AddressSnapshot,
    string? DestinationCityCode,
    IReadOnlyList<CartFactsGroup> Groups,
    CartFactsGoodsTotals Totals);
