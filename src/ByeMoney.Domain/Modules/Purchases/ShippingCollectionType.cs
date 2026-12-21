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
    public const string Default = CourierDropOff;

    public static string ToCode(ShippingCollectionType value) => value switch
    {
        ShippingCollectionType.PickUp => PickUp,
        ShippingCollectionType.CourierDropOff => CourierDropOff,
        ShippingCollectionType.PostexDropOff => PostexDropOff,
        _ => throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidCollectionType)
    };

    public static bool TryFromCode(
        string? code,
        out ShippingCollectionType value,
        bool ignoreCase = false)
    {
        var normalized = code?.Trim();
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        if (string.Equals(normalized, PickUp, comparison))
        {
            value = ShippingCollectionType.PickUp;
            return true;
        }

        if (string.Equals(normalized, CourierDropOff, comparison))
        {
            value = ShippingCollectionType.CourierDropOff;
            return true;
        }

        if (string.Equals(normalized, PostexDropOff, comparison))
        {
            value = ShippingCollectionType.PostexDropOff;
            return true;
        }

        value = default;
        return false;
    }

    public static ShippingCollectionType FromCode(string? code) =>
        TryFromCode(code, out var value)
            ? value
            : throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidCollectionType);
}
