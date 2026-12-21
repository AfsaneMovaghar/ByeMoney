using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

public enum ShippingCollectionType
{
    PickUp = 1,
    CourierDropOff = 2,
    PostexDropOff = 3
}

/// <summary>
/// نگاشت مقدار متعارف رشته‌ای روش جمع‌آوری ارسال مطابق قرارداد فعلی پستکس.
/// </summary>
public static class ShippingCollectionTypeCodes
{
    public const string PickUp = "pick_up";
    public const string CourierDropOff = "courier_drop_off";
    public const string PostexDropOff = "postex_drop_off";

    public static string ToCode(ShippingCollectionType value) => value switch
    {
        ShippingCollectionType.PickUp => PickUp,
        ShippingCollectionType.CourierDropOff => CourierDropOff,
        ShippingCollectionType.PostexDropOff => PostexDropOff,
        _ => throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidCollectionType)
    };

    public static ShippingCollectionType FromCode(string? code)
    {
        var normalized = code?.Trim();
        return normalized switch
        {
            PickUp => ShippingCollectionType.PickUp,
            CourierDropOff => ShippingCollectionType.CourierDropOff,
            PostexDropOff => ShippingCollectionType.PostexDropOff,
            _ => throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidCollectionType)
        };
    }
}
