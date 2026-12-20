using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// مبدأ ارسال متعلق به یک فروشنده (<see cref="SellerId"/>) و مستقل از سایت محل فروش (<c>ScopeId</c>).
/// شناسهٔ پایدار <see cref="OriginId"/> پس از ساخت تغییر نمی‌کند.
/// برای فروشگاه فعلی (<see cref="FinancialScope.TarheElahi"/>) تخصیص منطقه الزامی است،
/// و فروشگاه‌های آینده می‌توانند بدون منطقه فعالیت کنند.
/// </summary>
public sealed class ShippingOrigin : BaseEntity<ShippingOriginId>
{
    public const int OriginIdMaxLength = ShippingSlugRule.MaxLength;
    public const int DisplayNameMaxLength = Cart.ShippingOriginLabelMaxLength;

    public string OriginId { get; private set; } = null!;
    public string SellerId { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public ShippingRegionId? RegionId { get; private set; }
    public ShippingSenderProfile? SenderProfile { get; private set; }
    public bool IsActive { get; private set; }

    public bool HasSenderProfile => SenderProfile is not null;

    private ShippingOrigin() { }

    /// <summary>
    /// آیا برای این فروشنده تخصیص منطقه الزامی است؛ الزام فقط برای فروشگاه فعلی اعمال می‌شود.
    /// </summary>
    public static bool RequiresRegion(string sellerId) =>
        string.Equals(sellerId, FinancialScope.TarheElahi, StringComparison.Ordinal);

    public static ShippingOrigin Create(
        ShippingOriginId id,
        string originId,
        string sellerId,
        string displayName,
        ShippingRegion? region = null,
        ShippingSenderProfile? senderProfile = null,
        bool isActive = false)
    {
        if (id.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.ShippingOrigin_InvalidId);
        }

        var validatedSellerId = FinancialScope.Require(sellerId);
        var normalizedOriginId = originId?.Trim() ?? string.Empty;
        if (!ShippingSlugRule.IsValid(normalizedOriginId))
        {
            throw new DomainException(DomainErrors.ShippingOrigin_InvalidOriginId);
        }

        var normalizedDisplayName = NormalizeDisplayName(displayName);
        ValidateRegionAssignment(validatedSellerId, region);
        if (isActive)
        {
            ValidateActiveSender(senderProfile);
            ValidateActiveRegion(region);
        }

        return new ShippingOrigin
        {
            Id = id,
            OriginId = normalizedOriginId,
            SellerId = validatedSellerId,
            DisplayName = normalizedDisplayName,
            RegionId = region?.Id,
            SenderProfile = senderProfile,
            IsActive = isActive
        };
    }

    /// <summary>
    /// تغییر عنوان نمایشی بدون تغییر شناسهٔ پایدار <see cref="OriginId"/>، مالک یا منطقه.
    /// </summary>
    public void UpdateDisplayName(string displayName)
    {
        var normalized = NormalizeDisplayName(displayName);
        if (string.Equals(DisplayName, normalized, StringComparison.Ordinal))
        {
            return;
        }

        DisplayName = normalized;
        UpdatedAt = DateTime.UtcNow;
    }

    /// <summary>
    /// انتساب مبدأ به منطقهٔ متعلق به همان مالک؛ تغییر منطقه روی <see cref="OriginId"/> اثری ندارد.
    /// </summary>
    public void AssignRegion(ShippingRegion? region)
    {
        ValidateRegionAssignment(SellerId, region);
        if (IsActive)
        {
            ValidateActiveRegion(region);
        }

        var newRegionId = region?.Id;
        if (RegionId == newRegionId)
        {
            return;
        }

        RegionId = newRegionId;
        UpdatedAt = DateTime.UtcNow;
    }

    public void UpdateSenderProfile(ShippingSenderProfile? senderProfile)
    {
        if (IsActive)
        {
            ValidateActiveSender(senderProfile);
        }

        if (Equals(SenderProfile, senderProfile))
        {
            return;
        }

        SenderProfile = senderProfile;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Activate(ShippingRegion? region)
    {
        ValidateRegionAssignment(SellerId, region);
        if (RegionId != region?.Id)
        {
            throw new DomainException(DomainErrors.ShippingOrigin_RegionMismatch);
        }

        ValidateActiveSender(SenderProfile);
        ValidateActiveRegion(region);
        if (IsActive)
        {
            return;
        }

        IsActive = true;
        UpdatedAt = DateTime.UtcNow;
    }

    public void Deactivate()
    {
        if (!IsActive)
        {
            return;
        }

        IsActive = false;
        UpdatedAt = DateTime.UtcNow;
    }

    private static void ValidateActiveSender(ShippingSenderProfile? senderProfile)
    {
        if (senderProfile is null || senderProfile.IsSample())
        {
            throw new DomainException(DomainErrors.ShippingOrigin_ActiveSenderRequired);
        }
    }

    private static void ValidateActiveRegion(ShippingRegion? region)
    {
        if (region is { IsActive: false })
        {
            throw new DomainException(DomainErrors.ShippingOrigin_ActiveRegionRequired);
        }
    }

    private static void ValidateRegionAssignment(string sellerId, ShippingRegion? region)
    {
        if (region is null)
        {
            if (RequiresRegion(sellerId))
            {
                throw new DomainException(DomainErrors.ShippingOrigin_RegionRequiredForSeller);
            }

            return;
        }

        if (!string.Equals(region.SellerId, sellerId, StringComparison.Ordinal))
        {
            throw new DomainException(DomainErrors.ShippingOrigin_RegionSellerMismatch);
        }
    }

    private static string NormalizeDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new DomainException(DomainErrors.ShippingOrigin_DisplayNameRequired);
        }

        var trimmed = displayName.Trim();
        if (trimmed.Length > DisplayNameMaxLength)
        {
            throw new DomainException(DomainErrors.ShippingOrigin_DisplayNameTooLong);
        }

        return trimmed;
    }
}
