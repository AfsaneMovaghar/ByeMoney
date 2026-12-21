using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// تنظیمات مستقل ارسال برای هر مبدأ (<see cref="ShippingOrigin"/>).
/// به منطقه (<see cref="ShippingRegion"/>) وابسته نیست و فروشنده را تکرار نمی‌کند.
/// نرخ تبدیل ریال به نور و کلید پستکس سراسری می‌مانند و در این موجودیت ذخیره نمی‌شوند.
/// </summary>
public sealed class ShippingOriginSetting : BaseEntity<ShippingOriginId>
{
    public const int CostModeMaxLength = 20;
    public const int PackagingModeMaxLength = 20;
    public const int CollectionTypeMaxLength = 30;
    public const int DispatchCodeMaxLength = ShippingDispatchCodeRule.MaxLength;
    public const decimal MaxWholeNoorAmount = 999_999_999_999_999_999m;

    public ShippingCostMode CostMode { get; private set; }
    public decimal? FixedAmountInNoor { get; private set; }
    public decimal? FreeShippingThresholdInNoor { get; private set; }
    public ShippingPackagingMode PackagingMode { get; private set; }
    public decimal PackagingAmountInNoor { get; private set; }
    public ShippingCollectionType CollectionType { get; private set; }
    public string CourierCode { get; private set; } = null!;
    public string ServiceType { get; private set; } = null!;

    private ShippingOriginSetting() { }

    public static ShippingOriginSetting Create(
        ShippingOriginId shippingOriginId,
        ShippingCostMode costMode,
        decimal? fixedAmountInNoor,
        ShippingPackagingMode packagingMode,
        ShippingCollectionType collectionType,
        string courierCode,
        string serviceType,
        decimal? freeShippingThresholdInNoor = null,
        decimal packagingAmountInNoor = 0m)
    {
        if (shippingOriginId.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.ShippingOrigin_InvalidId);
        }

        ValidateState(
            costMode,
            fixedAmountInNoor,
            freeShippingThresholdInNoor,
            packagingMode,
            packagingAmountInNoor,
            collectionType,
            courierCode,
            serviceType,
            out var normalizedCourier,
            out var normalizedService);

        return new ShippingOriginSetting
        {
            Id = shippingOriginId,
            CostMode = costMode,
            FixedAmountInNoor = fixedAmountInNoor,
            FreeShippingThresholdInNoor = freeShippingThresholdInNoor,
            PackagingMode = packagingMode,
            PackagingAmountInNoor = packagingAmountInNoor,
            CollectionType = collectionType,
            CourierCode = normalizedCourier,
            ServiceType = normalizedService
        };
    }

    /// <summary>
    /// به‌روزرسانی اتمی تمام تنظیمات ارسال مبدأ.
    /// اگر هر یک از مقادیر نامعتبر باشد، وضعیت قبلی دست‌نخورده باقی می‌ماند.
    /// </summary>
    public void Update(
        ShippingCostMode costMode,
        decimal? fixedAmountInNoor,
        decimal? freeShippingThresholdInNoor,
        ShippingPackagingMode packagingMode,
        decimal packagingAmountInNoor,
        ShippingCollectionType collectionType,
        string courierCode,
        string serviceType)
    {
        ValidateState(
            costMode,
            fixedAmountInNoor,
            freeShippingThresholdInNoor,
            packagingMode,
            packagingAmountInNoor,
            collectionType,
            courierCode,
            serviceType,
            out var normalizedCourier,
            out var normalizedService);

        if (CostMode == costMode
            && FixedAmountInNoor == fixedAmountInNoor
            && FreeShippingThresholdInNoor == freeShippingThresholdInNoor
            && PackagingMode == packagingMode
            && PackagingAmountInNoor == packagingAmountInNoor
            && CollectionType == collectionType
            && string.Equals(CourierCode, normalizedCourier, StringComparison.Ordinal)
            && string.Equals(ServiceType, normalizedService, StringComparison.Ordinal))
        {
            return;
        }

        CostMode = costMode;
        FixedAmountInNoor = fixedAmountInNoor;
        FreeShippingThresholdInNoor = freeShippingThresholdInNoor;
        PackagingMode = packagingMode;
        PackagingAmountInNoor = packagingAmountInNoor;
        CollectionType = collectionType;
        CourierCode = normalizedCourier;
        ServiceType = normalizedService;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// تغییر حالت محاسبهٔ هزینهٔ ارسال بدون پاک‌کردن مبلغ ثابت ذخیره‌شده.
    /// </summary>
    public void ChangeCostMode(ShippingCostMode costMode)
    {
        ValidateCostMode(costMode);
        if (costMode == ShippingCostMode.Fixed && !FixedAmountInNoor.HasValue)
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_FixedAmountRequired);
        }

        if (CostMode == costMode)
        {
            return;
        }

        CostMode = costMode;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// تغییر حالت بسته‌بندی بدون پاک‌کردن هزینهٔ دستی ذخیره‌شده.
    /// ترکیب بسته‌بندی پستکس با هزینهٔ ثابت مجاز است و اثر واقعی در مرحلهٔ محاسبه تعیین می‌شود.
    /// </summary>
    public void ChangePackagingMode(ShippingPackagingMode packagingMode)
    {
        ValidatePackagingMode(packagingMode);
        if (PackagingMode == packagingMode)
        {
            return;
        }

        PackagingMode = packagingMode;
        UpdatedAt = DateTime.UtcNow;
    }

    private static void ValidateState(
        ShippingCostMode costMode,
        decimal? fixedAmountInNoor,
        decimal? freeShippingThresholdInNoor,
        ShippingPackagingMode packagingMode,
        decimal packagingAmountInNoor,
        ShippingCollectionType collectionType,
        string courierCode,
        string serviceType,
        out string normalizedCourier,
        out string normalizedService)
    {
        ValidateCostMode(costMode);
        ValidatePackagingMode(packagingMode);
        ValidateCollectionType(collectionType);

        if (fixedAmountInNoor.HasValue)
        {
            ValidateWholeNoorAmount(fixedAmountInNoor.Value);
        }
        else if (costMode == ShippingCostMode.Fixed)
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_FixedAmountRequired);
        }

        if (freeShippingThresholdInNoor.HasValue)
        {
            ValidateWholeNoorAmount(freeShippingThresholdInNoor.Value);
        }

        ValidateWholeNoorAmount(packagingAmountInNoor);

        normalizedCourier = ShippingDispatchCodeRule.RequireNormalized(
            courierCode,
            DomainErrors.ShippingOriginSetting_InvalidCourierCode);
        normalizedService = ShippingDispatchCodeRule.RequireNormalized(
            serviceType,
            DomainErrors.ShippingOriginSetting_InvalidServiceType);

        if (!ShippingDispatchCodeRule.IsCourierServiceCompatible(normalizedCourier, normalizedService))
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_IncompatibleCourierService);
        }
    }

    private static void ValidateCostMode(ShippingCostMode costMode)
    {
        if (!Enum.IsDefined(costMode))
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidCostMode);
        }
    }

    private static void ValidatePackagingMode(ShippingPackagingMode packagingMode)
    {
        if (!Enum.IsDefined(packagingMode))
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidPackagingMode);
        }
    }

    private static void ValidateCollectionType(ShippingCollectionType collectionType)
    {
        if (!Enum.IsDefined(collectionType))
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidCollectionType);
        }
    }

    private static void ValidateWholeNoorAmount(decimal amount)
    {
        if (amount < 0m || amount > MaxWholeNoorAmount || decimal.Truncate(amount) != amount)
        {
            throw new DomainException(DomainErrors.ShippingOriginSetting_InvalidAmount);
        }
    }
}
