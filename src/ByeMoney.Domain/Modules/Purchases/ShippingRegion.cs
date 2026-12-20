using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// منطقهٔ ارسال متعلق به یک فروشنده (<see cref="SellerId"/>) و مستقل از سایت محل فروش (<c>ScopeId</c>).
/// هیچ فهرست سراسری از مناطق در دامنه تحمیل نمی‌شود.
/// </summary>
public sealed class ShippingRegion : BaseEntity<ShippingRegionId>
{
    public const int CodeMaxLength = ShippingSlugRule.MaxLength;
    public const int DisplayNameMaxLength = Cart.ShippingOriginLabelMaxLength;

    public string SellerId { get; private set; } = null!;
    public string Code { get; private set; } = null!;
    public string DisplayName { get; private set; } = null!;
    public bool IsActive { get; private set; }

    private ShippingRegion() { }

    public static ShippingRegion Create(
        ShippingRegionId id,
        string sellerId,
        string code,
        string displayName,
        bool isActive = true)
    {
        if (id.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.ShippingRegion_InvalidId);
        }

        var validatedSellerId = FinancialScope.Require(sellerId);
        var normalizedCode = code?.Trim() ?? string.Empty;
        if (!ShippingSlugRule.IsValid(normalizedCode))
        {
            throw new DomainException(DomainErrors.ShippingRegion_InvalidCode);
        }

        var normalizedDisplayName = NormalizeDisplayName(displayName);

        return new ShippingRegion
        {
            Id = id,
            SellerId = validatedSellerId,
            Code = normalizedCode,
            DisplayName = normalizedDisplayName,
            IsActive = isActive
        };
    }

    /// <summary>
    /// تغییر عنوان نمایشی بدون دست‌زدن به شناسهٔ داخلی، کد پایدار یا مالک منطقه.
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

    public void Activate()
    {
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

    private static string NormalizeDisplayName(string displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName))
        {
            throw new DomainException(DomainErrors.ShippingRegion_DisplayNameRequired);
        }

        var trimmed = displayName.Trim();
        if (trimmed.Length > DisplayNameMaxLength)
        {
            throw new DomainException(DomainErrors.ShippingRegion_DisplayNameTooLong);
        }

        return trimmed;
    }
}
