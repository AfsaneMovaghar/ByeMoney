namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;

/// <summary>
/// محدودهٔ دسترسی منطقه‌ای کاربر جاری در پنل سفارش‌ها و ارسال.
/// اگر <see cref="IsRestricted"/> نباشد، کاربر مدیر غیرمحدود است و به تمام سفارش‌ها (شامل قدیمی‌های بدون منطقه) دسترسی دارد.
/// </summary>
public sealed record ShippingRegionAccessScope(
    bool IsRestricted,
    IReadOnlySet<Guid> AllowedRegionIds)
{
    public static readonly ShippingRegionAccessScope Unrestricted =
        new(false, new HashSet<Guid>());

    public bool CanAccessRegion(Guid? regionId)
    {
        if (!IsRestricted)
        {
            return true;
        }

        return regionId is Guid id && id != Guid.Empty && AllowedRegionIds.Contains(id);
    }
}

public interface IShippingRegionAccessService
{
    Task<ShippingRegionAccessScope> GetScopeAsync(CancellationToken ct);

    Task EnsureCanAccessRegionAsync(Guid? regionId, CancellationToken ct);

    /// <summary>
    /// جلوگیری از تغییر مناطق، مبدأها، تنظیمات یا انتساب مسئولان توسط مسئول منطقهٔ محدودشده.
    /// </summary>
    Task EnsureUnrestrictedAsync(CancellationToken ct);
}
