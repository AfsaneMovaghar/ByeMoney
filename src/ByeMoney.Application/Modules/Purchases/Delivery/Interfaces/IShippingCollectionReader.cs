using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;

/// <summary>
/// روش جمع‌آوری سراسری استرپی. ساخت مرسوله همین مقدار را می‌خواند و بدنهٔ درخواست ادمین آن را عوض نمی‌کند.
/// </summary>
public interface IShippingCollectionReader
{
    Task<ShippingCollectionRead> ReadAsync(CancellationToken ct);
}

public enum ShippingCollectionStatus
{
    Found,
    Unavailable
}

public sealed record ShippingCollectionRead(
    ShippingCollectionStatus Status,
    string? CollectionType,
    string? CourierCode = null,
    string? ServiceType = null)
{
    public static ShippingCollectionRead Found(
        string collectionType, string? courierCode = null, string? serviceType = null) =>
        new(ShippingCollectionStatus.Found, collectionType, courierCode, serviceType);

    public static ShippingCollectionRead Unavailable() =>
        new(ShippingCollectionStatus.Unavailable, null);
}

/// <summary>
/// کوریر و سرویس پیش‌فرض پستکس. تهی یا خارج از الگوی شناسه به پیش‌فرض برمی‌گردد.
/// </summary>
public static class ShippingDispatchCodes
{
    public const string DefaultCourier = ShippingDispatchCodeRule.DefaultCourier;

    public const string DefaultServiceType = ShippingDispatchCodeRule.DefaultServiceType;

    public static string NormalizeCourier(string? value) => Normalize(value, DefaultCourier);

    public static string NormalizeService(string? value) => Normalize(value, DefaultServiceType);

    private static string Normalize(string? value, string fallback) =>
        ShippingDispatchCodeRule.TryNormalize(value, out var normalized)
            ? normalized
            : fallback;
}

public static class ShippingCollectionTypes
{
    public const string PickUp = ShippingCollectionTypeCodes.PickUp;

    public const string CourierDropOff = ShippingCollectionTypeCodes.CourierDropOff;

    public const string PostexDropOff = ShippingCollectionTypeCodes.PostexDropOff;

    public const string Default = ShippingCollectionTypeCodes.Default;

    public static bool IsAllowed(string? value, out string normalized)
    {
        if (ShippingCollectionTypeCodes.TryFromCode(value, out var parsed, ignoreCase: true))
        {
            normalized = ShippingCollectionTypeCodes.ToCode(parsed);
            return true;
        }

        normalized = string.Empty;
        return false;
    }
}
