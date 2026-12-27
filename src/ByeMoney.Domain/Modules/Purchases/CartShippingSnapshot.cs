using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// مشخصات فرستندهٔ فریزشده در لحظهٔ ثبت پیشنهاد ارسال (مستقل از پروفایل زنده و جدول شهرها).
/// این داده داخلی است و در پاسخ‌های خریدار یا عمومی منتشر نمی‌شود.
/// </summary>
public sealed record ShippingSenderSnapshot(
    string FirstName,
    string LastName,
    string MobileNo,
    string TelephoneNo,
    string? CompanyName,
    string? NationalCode,
    string Address,
    int CityId,
    string CityName,
    string? PostCode,
    double? Lat,
    double? Lon)
{
    public bool HasPickupCoordinates =>
        Lat is double lat &&
        Lon is double lon &&
        double.IsFinite(lat) &&
        double.IsFinite(lon) &&
        lat is >= -90 and <= 90 &&
        lon is >= -180 and <= 180;

    public bool IsValid(bool requireCoordinates)
    {
        if (!IsValidRequiredText(FirstName, ShippingSenderProfile.NameMaxLength)
            || !IsValidRequiredText(LastName, ShippingSenderProfile.NameMaxLength)
            || !IsValidRequiredText(MobileNo, ShippingSenderProfile.PhoneMaxLength)
            || !IsValidRequiredText(TelephoneNo, ShippingSenderProfile.PhoneMaxLength)
            || !IsValidOptionalText(CompanyName, ShippingSenderProfile.CompanyNameMaxLength)
            || !IsValidOptionalText(NationalCode, ShippingSenderProfile.NationalCodeMaxLength)
            || !IsValidRequiredText(Address, ShippingSenderProfile.AddressMaxLength)
            || CityId < 1
            || !IsValidRequiredText(CityName, ShippingSenderProfile.CityNameMaxLength)
            || !IsValidOptionalText(PostCode, ShippingSenderProfile.PostCodeMaxLength))
        {
            return false;
        }

        if (Lat.HasValue != Lon.HasValue)
        {
            return false;
        }

        if (Lat.HasValue && !HasPickupCoordinates)
        {
            return false;
        }

        if (requireCoordinates && !HasPickupCoordinates)
        {
            return false;
        }

        return !ShippingSenderProfile.IsSample(MobileNo, TelephoneNo, Address, CityName);
    }

    public static ShippingSenderSnapshot FromProfile(ShippingSenderProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return new ShippingSenderSnapshot(
            profile.FirstName,
            profile.LastName,
            profile.MobileNo,
            profile.TelephoneNo,
            profile.CompanyName,
            profile.NationalCode,
            profile.Address,
            profile.CityId,
            profile.CityName,
            profile.PostCode,
            profile.Lat,
            profile.Lon);
    }

    private static bool IsValidRequiredText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength;

    private static bool IsValidOptionalText(string? value, int maxLength) =>
        value is null || (!string.IsNullOrWhiteSpace(value) && value.Trim().Length <= maxLength);
}

/// <summary>
/// اطلاعات تکمیلی ارسال که در مسیر I19 هنگام تثبیت پیشنهاد ذخیره می‌شود و
/// تاریخچه و ساخت/بازیابی مرسوله را از تغییرات بعدی مبدأ، منطقه و تنظیمات جدا نگه می‌دارد.
/// فیلدهای موجود روی سبد/گروه (شناسه و عنوان مبدأ، آدرس، مبلغ کل ارسال، بسته‌بندی و برآورد حامل)
/// اینجا تکرار نمی‌شوند.
/// </summary>
public sealed record CartShippingSnapshot(
    Guid? RegionId,
    string? RegionCode,
    string? RegionDisplayName,
    int DestinationCityCode,
    ShippingSenderSnapshot Sender,
    ShippingCollectionType CollectionType,
    string CourierCode,
    string ServiceType,
    ShippingCostMode ConfiguredCostMode,
    ShippingPackagingMode ConfiguredPackagingMode,
    ShippingCostMode AppliedCostMode,
    ShippingPackagingMode AppliedPackagingMode,
    bool IsFreeShipping,
    decimal BaseShippingAmountInNoor,
    bool UsedFallback,
    string? FallbackReason)
{
    public const int FallbackReasonMaxLength = 100;

    public bool IsValidForFreeze() => GetFreezeValidationError() is null;

    public bool IsValidForShipment()
    {
        if (DestinationCityCode < 1
            || Sender is null
            || !Enum.IsDefined(CollectionType)
            || !ShippingDispatchCodeRule.TryNormalize(CourierCode, out var courier)
            || !ShippingDispatchCodeRule.TryNormalize(ServiceType, out var service)
            || !ShippingDispatchCodeRule.IsCourierServiceCompatible(courier, service))
        {
            return false;
        }

        var requireCoordinates = CollectionType == ShippingCollectionType.PickUp;
        return Sender.IsValid(requireCoordinates);
    }

    public static CartShippingSnapshot Create(
        ShippingRegion? region,
        int destinationCityCode,
        ShippingSenderProfile senderProfile,
        ShippingOriginSetting setting,
        ShippingCostMode appliedCostMode,
        ShippingPackagingMode appliedPackagingMode,
        bool isFreeShipping,
        decimal baseShippingAmountInNoor,
        bool usedFallback,
        string? fallbackReason)
    {
        ArgumentNullException.ThrowIfNull(senderProfile);
        ArgumentNullException.ThrowIfNull(setting);

        var snapshot = new CartShippingSnapshot(
            region?.Id.Value,
            region?.Code,
            region?.DisplayName,
            destinationCityCode,
            ShippingSenderSnapshot.FromProfile(senderProfile),
            setting.CollectionType,
            setting.CourierCode,
            setting.ServiceType,
            setting.CostMode,
            setting.PackagingMode,
            appliedCostMode,
            appliedPackagingMode,
            isFreeShipping,
            baseShippingAmountInNoor,
            usedFallback,
            string.IsNullOrWhiteSpace(fallbackReason) ? null : fallbackReason.Trim());

        var error = snapshot.GetFreezeValidationError();
        if (error is not null)
        {
            throw new DomainException(error);
        }

        return snapshot;
    }

    private string? GetFreezeValidationError()
    {
        if (!HasValidRegion())
        {
            return DomainErrors.ShippingOrigin_RegionMismatch;
        }

        if (DestinationCityCode < 1 || Sender is null)
        {
            return DomainErrors.ShippingSenderProfile_InvalidField;
        }

        if (!Enum.IsDefined(CollectionType))
        {
            return DomainErrors.ShippingOriginSetting_InvalidCollectionType;
        }

        if (!ShippingDispatchCodeRule.TryNormalize(CourierCode, out var courier))
        {
            return DomainErrors.ShippingOriginSetting_InvalidCourierCode;
        }

        if (!ShippingDispatchCodeRule.TryNormalize(ServiceType, out var service))
        {
            return DomainErrors.ShippingOriginSetting_InvalidServiceType;
        }

        if (!ShippingDispatchCodeRule.IsCourierServiceCompatible(courier, service))
        {
            return DomainErrors.ShippingOriginSetting_IncompatibleCourierService;
        }

        var requireCoordinates = CollectionType == ShippingCollectionType.PickUp;
        if (!Sender.IsValid(requireCoordinates))
        {
            return requireCoordinates && !Sender.HasPickupCoordinates
                ? DomainErrors.ShippingSenderProfile_InvalidCoordinates
                : DomainErrors.ShippingSenderProfile_InvalidField;
        }

        if (!Enum.IsDefined(ConfiguredCostMode) || !Enum.IsDefined(AppliedCostMode))
        {
            return DomainErrors.ShippingOriginSetting_InvalidCostMode;
        }

        if (!Enum.IsDefined(ConfiguredPackagingMode) || !Enum.IsDefined(AppliedPackagingMode))
        {
            return DomainErrors.ShippingOriginSetting_InvalidPackagingMode;
        }

        if (BaseShippingAmountInNoor < 0m
            || BaseShippingAmountInNoor > ShippingOriginSetting.MaxWholeNoorAmount
            || decimal.Truncate(BaseShippingAmountInNoor) != BaseShippingAmountInNoor)
        {
            return DomainErrors.ShippingOriginSetting_InvalidAmount;
        }

        if (UsedFallback)
        {
            if (string.IsNullOrWhiteSpace(FallbackReason) || FallbackReason.Trim().Length > FallbackReasonMaxLength)
            {
                return DomainErrors.ShippingOriginSetting_InvalidAmount;
            }
        }
        else if (FallbackReason is not null)
        {
            return DomainErrors.ShippingOriginSetting_InvalidAmount;
        }

        if (IsFreeShipping && (BaseShippingAmountInNoor != 0m || UsedFallback))
        {
            return DomainErrors.ShippingOriginSetting_InvalidAmount;
        }

        return null;
    }

    private bool HasValidRegion()
    {
        var hasAnyRegion = RegionId.HasValue || RegionCode is not null || RegionDisplayName is not null;
        if (!hasAnyRegion)
        {
            return true;
        }

        return RegionId is { } regionId
            && regionId != Guid.Empty
            && !string.IsNullOrWhiteSpace(RegionCode)
            && RegionCode.Trim().Length <= ShippingRegion.CodeMaxLength
            && !string.IsNullOrWhiteSpace(RegionDisplayName)
            && RegionDisplayName.Trim().Length <= ShippingRegion.DisplayNameMaxLength;
    }
}
