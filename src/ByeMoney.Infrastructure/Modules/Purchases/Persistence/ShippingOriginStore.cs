using System.Data;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ShippingOriginStore(ApplicationDbContext db) : IShippingOriginStore
{
    public async Task<IReadOnlyList<ShippingRegion>> GetRegionsForSellerAsync(
        string sellerId,
        CancellationToken ct) =>
        await db.Set<ShippingRegion>()
            .Where(r => r.SellerId == sellerId)
            .OrderBy(r => r.Code)
            .ToListAsync(ct);

    public async Task<ShippingRegion?> GetRegionByIdAsync(
        ShippingRegionId regionId,
        string sellerId,
        CancellationToken ct) =>
        await db.Set<ShippingRegion>()
            .FirstOrDefaultAsync(r => r.Id == regionId && r.SellerId == sellerId, ct);

    public async Task<ShippingRegion?> GetRegionByCodeAsync(
        string code,
        string sellerId,
        CancellationToken ct) =>
        await db.Set<ShippingRegion>()
            .FirstOrDefaultAsync(r => r.Code == code && r.SellerId == sellerId, ct);

    public void AddRegion(ShippingRegion region) =>
        db.Set<ShippingRegion>().Add(region);

    public async Task<IReadOnlyDictionary<ShippingRegionId, RegionOriginCounts>> GetOriginCountsByRegionAsync(
        string sellerId,
        CancellationToken ct)
    {
        var rows = await db.Set<ShippingOrigin>()
            .AsNoTracking()
            .Where(o => o.SellerId == sellerId && o.RegionId != null)
            .GroupBy(o => o.RegionId!.Value)
            .Select(group => new
            {
                RegionId = group.Key,
                TotalCount = group.Count(),
                ActiveCount = group.Count(o => o.IsActive)
            })
            .ToListAsync(ct);

        return rows.ToDictionary(
            row => row.RegionId,
            row => new RegionOriginCounts(row.TotalCount, row.ActiveCount));
    }

    public async Task<int> CountActiveOriginsInRegionAsync(
        ShippingRegionId regionId,
        CancellationToken ct) =>
        await db.Set<ShippingOrigin>()
            .CountAsync(o => o.RegionId == regionId && o.IsActive, ct);

    public async Task<IReadOnlyList<ShippingOrigin>> GetOriginsForSellerAsync(
        string sellerId,
        ShippingRegionId? regionId,
        bool? isActive,
        CancellationToken ct)
    {
        var query = db.Set<ShippingOrigin>()
            .Where(o => o.SellerId == sellerId);

        if (regionId.HasValue)
        {
            query = query.Where(o => o.RegionId == regionId.Value);
        }

        if (isActive.HasValue)
        {
            query = query.Where(o => o.IsActive == isActive.Value);
        }

        return await query
            .OrderBy(o => o.OriginId)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<CatalogShippingOriginResponse>> GetActiveCatalogOriginsAsync(
        string sellerId,
        string? regionCode,
        CancellationToken ct)
    {
        var query =
            from origin in db.Set<ShippingOrigin>().AsNoTracking()
            join region in db.Set<ShippingRegion>().AsNoTracking()
                on origin.RegionId equals (ShippingRegionId?)region.Id
            where origin.SellerId == sellerId
                && origin.IsActive
                && origin.SenderProfile != null
                && region.SellerId == sellerId
                && region.IsActive
            select new { origin, region };

        if (!string.IsNullOrEmpty(regionCode))
        {
            query = query.Where(x => x.region.Code == regionCode);
        }

        return await query
            .OrderBy(x => x.region.Code)
            .ThenBy(x => x.origin.OriginId)
            .Select(x => new CatalogShippingOriginResponse(
                x.origin.OriginId,
                x.origin.DisplayName,
                new CatalogShippingRegionResponse(
                    x.region.Id.Value,
                    x.region.Code,
                    x.region.DisplayName)))
            .ToListAsync(ct);
    }

    public async Task<ShippingOrigin?> GetOriginBySlugAsync(
        string originId,
        CancellationToken ct) =>
        await db.Set<ShippingOrigin>()
            .FirstOrDefaultAsync(o => o.OriginId == originId, ct);

    public async Task<ShippingOrigin?> GetOriginBySlugForSellerAsync(
        string originId,
        string sellerId,
        CancellationToken ct) =>
        await db.Set<ShippingOrigin>()
            .FirstOrDefaultAsync(o => o.OriginId == originId && o.SellerId == sellerId, ct);

    public async Task<IReadOnlyDictionary<string, ShippingOrigin>> GetOriginsBySlugsAsync(
        IReadOnlyCollection<string> originIds,
        CancellationToken ct)
    {
        if (originIds.Count == 0)
        {
            return new Dictionary<string, ShippingOrigin>(StringComparer.OrdinalIgnoreCase);
        }

        var origins = await db.Set<ShippingOrigin>()
            .AsNoTracking()
            .Where(o => originIds.Contains(o.OriginId))
            .ToListAsync(ct);

        return origins.ToDictionary(o => o.OriginId, StringComparer.OrdinalIgnoreCase);
    }

    public void AddOrigin(ShippingOrigin origin) =>
        db.Set<ShippingOrigin>().Add(origin);

    public async Task<ShippingOriginSetting?> GetOriginSettingAsync(
        ShippingOriginId shippingOriginId,
        CancellationToken ct) =>
        await db.Set<ShippingOriginSetting>()
            .FirstOrDefaultAsync(s => s.Id == shippingOriginId, ct);

    public async Task<IReadOnlyDictionary<ShippingOriginId, ShippingOriginSetting>> GetOriginSettingsByIdsAsync(
        IReadOnlyCollection<ShippingOriginId> shippingOriginIds,
        CancellationToken ct)
    {
        if (shippingOriginIds.Count == 0)
        {
            return new Dictionary<ShippingOriginId, ShippingOriginSetting>();
        }

        var settings = await db.Set<ShippingOriginSetting>()
            .AsNoTracking()
            .Where(s => shippingOriginIds.Contains(s.Id))
            .ToListAsync(ct);

        return settings.ToDictionary(s => s.Id);
    }

    public async Task<IReadOnlySet<ShippingOriginId>> GetOriginIdsWithSettingsAsync(
        IReadOnlyCollection<ShippingOriginId> shippingOriginIds,
        CancellationToken ct)
    {
        if (shippingOriginIds.Count == 0)
        {
            return new HashSet<ShippingOriginId>();
        }

        var ids = await db.Set<ShippingOriginSetting>()
            .AsNoTracking()
            .Where(s => shippingOriginIds.Contains(s.Id))
            .Select(s => s.Id)
            .ToListAsync(ct);

        return ids.ToHashSet();
    }

    public void AddOriginSetting(ShippingOriginSetting setting) =>
        db.Set<ShippingOriginSetting>().Add(setting);

    public async Task<Result<T>> ExecuteMutationAsync<T>(
        Func<Task<Result<T>>> operation,
        CancellationToken ct)
    {
        // Serializable prevents write skew between region deactivation, origin activation,
        // origin relocation and profile changes, where the requests read different rows.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var result = await operation();
            if (!result.IsSuccess)
            {
                await transaction.RollbackAsync(ct);
                db.ChangeTracker.Clear();
                return result;
            }

            await transaction.CommitAsync(ct);
            return result;
        }
        catch (Exception exception) when (IsConcurrentMutation(exception))
        {
            // Dispose rolls back an uncommitted transaction, including a failed commit.
            db.ChangeTracker.Clear();
            return Result<T>.Conflict(
                ApplicationErrors.ShippingOrigin_ConcurrentChange,
                ShippingOriginErrorCodes.ConcurrentChange);
        }
    }

    private static bool IsConcurrentMutation(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException
                { SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected })
            {
                return true;
            }
        }

        return false;
    }

    public async Task<ShippingOriginSaveResult> SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return ShippingOriginSaveResult.Saved;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: "IX_ShippingRegions_SellerId_Code"
               })
        {
            return ShippingOriginSaveResult.DuplicateRegionCode;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: "IX_ShippingOrigins_OriginId"
               })
        {
            return ShippingOriginSaveResult.DuplicateOriginId;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: "PK_ShippingOriginSettings"
               })
        {
            return ShippingOriginSaveResult.DuplicateOriginSetting;
        }
    }
}
