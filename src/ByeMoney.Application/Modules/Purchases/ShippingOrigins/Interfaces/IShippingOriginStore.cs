using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Common.Generic;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;

public enum ShippingOriginSaveResult
{
    Saved,
    DuplicateRegionCode,
    DuplicateOriginId,
    DuplicateOriginSetting
}

public interface IShippingOriginStore
{
    Task<IReadOnlyList<ShippingRegion>> GetRegionsForSellerAsync(
        string sellerId,
        CancellationToken ct);

    Task<ShippingRegion?> GetRegionByIdAsync(
        ShippingRegionId regionId,
        string sellerId,
        CancellationToken ct);

    Task<ShippingRegion?> GetRegionByCodeAsync(
        string code,
        string sellerId,
        CancellationToken ct);

    void AddRegion(ShippingRegion region);

    Task<IReadOnlyDictionary<ShippingRegionId, RegionOriginCounts>> GetOriginCountsByRegionAsync(
        string sellerId,
        CancellationToken ct);

    Task<int> CountActiveOriginsInRegionAsync(
        ShippingRegionId regionId,
        CancellationToken ct);

    Task<IReadOnlyList<ShippingOrigin>> GetOriginsForSellerAsync(
        string sellerId,
        ShippingRegionId? regionId,
        bool? isActive,
        CancellationToken ct);

    Task<IReadOnlyList<CatalogShippingOriginResponse>> GetActiveCatalogOriginsAsync(
        string sellerId,
        string? regionCode,
        CancellationToken ct);

    Task<ShippingOrigin?> GetOriginBySlugAsync(
        string originId,
        CancellationToken ct);

    Task<ShippingOrigin?> GetOriginBySlugForSellerAsync(
        string originId,
        string sellerId,
        CancellationToken ct);

    Task<IReadOnlyDictionary<string, ShippingOrigin>> GetOriginsBySlugsAsync(
        IReadOnlyCollection<string> originIds,
        CancellationToken ct);

    void AddOrigin(ShippingOrigin origin);

    Task<ShippingOriginSetting?> GetOriginSettingAsync(
        ShippingOriginId shippingOriginId,
        CancellationToken ct);

    Task<IReadOnlyDictionary<ShippingOriginId, ShippingOriginSetting>> GetOriginSettingsByIdsAsync(
        IReadOnlyCollection<ShippingOriginId> shippingOriginIds,
        CancellationToken ct);

    Task<IReadOnlySet<ShippingOriginId>> GetOriginIdsWithSettingsAsync(
        IReadOnlyCollection<ShippingOriginId> shippingOriginIds,
        CancellationToken ct);

    void AddOriginSetting(ShippingOriginSetting setting);

    // گروه عملیات مدیریتی که باید بررسی‌ها و ثبت تغییر را در یک تراکنش انجام دهد.
    Task<Result<T>> ExecuteMutationAsync<T>(Func<Task<Result<T>>> operation, CancellationToken ct);

    Task<ShippingOriginSaveResult> SaveChangesAsync(CancellationToken ct);
}
