using System.Data;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ByeMoney.Infrastructure.Modules.Geography.Persistence;

public sealed class GeographyStore(ApplicationDbContext db) : IGeographyStore
{
    public async Task<IReadOnlyList<Province>> GetAllProvincesAsync(CancellationToken ct) =>
        await db.Set<Province>()
            .OrderBy(p => p.PostexCode)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<City>> GetAllCitiesAsync(CancellationToken ct) =>
        await db.Set<City>()
            .OrderBy(c => c.PostexCode)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<Province>> GetAllProvincesReadOnlyAsync(CancellationToken ct) =>
        await db.Set<Province>()
            .AsNoTracking()
            .OrderBy(p => p.PostexCode)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

    public async Task<Province?> GetProvinceByIdReadOnlyAsync(ProvinceId provinceId, CancellationToken ct) =>
        await db.Set<Province>()
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == provinceId, ct);

    public async Task<City?> GetCityByIdReadOnlyAsync(CityId cityId, CancellationToken ct) =>
        await db.Set<City>()
            .AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == cityId, ct);

    public async Task<IReadOnlyList<City>> GetCitiesByProvinceIdReadOnlyAsync(ProvinceId provinceId, CancellationToken ct) =>
        await db.Set<City>()
            .AsNoTracking()
            .Where(c => c.ProvinceId == provinceId)
            .OrderBy(c => c.PostexCode)
            .ThenBy(c => c.Id)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<City>> GetCitiesByIdsReadOnlyAsync(IReadOnlyCollection<CityId> cityIds, CancellationToken ct)
    {
        if (cityIds.Count == 0)
        {
            return [];
        }

        return await db.Set<City>()
            .AsNoTracking()
            .Where(c => cityIds.Contains(c.Id))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<Province>> GetProvincesByIdsReadOnlyAsync(IReadOnlyCollection<ProvinceId> provinceIds, CancellationToken ct)
    {
        if (provinceIds.Count == 0)
        {
            return [];
        }

        return await db.Set<Province>()
            .AsNoTracking()
            .Where(p => provinceIds.Contains(p.Id))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<City>> GetAllCitiesReadOnlyAsync(CancellationToken ct) =>
        await db.Set<City>()
            .AsNoTracking()
            .OrderBy(c => c.PostexCode)
            .ThenBy(c => c.Id)
            .ToListAsync(ct);

    public async Task<GeographyDatasetSnapshot> GetDatasetSnapshotAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);

        var provinces = await db.Set<Province>()
            .AsNoTracking()
            .OrderBy(p => p.PostexCode)
            .ThenBy(p => p.Id)
            .ToListAsync(ct);

        var cities = await db.Set<City>()
            .AsNoTracking()
            .OrderBy(c => c.PostexCode)
            .ThenBy(c => c.Id)
            .ToListAsync(ct);

        await transaction.CommitAsync(ct);

        return new GeographyDatasetSnapshot(provinces, cities);
    }

    public void AddProvince(Province province) =>
        db.Set<Province>().Add(province);

    public void AddCity(City city) =>
        db.Set<City>().Add(city);

    public async Task<Result<T>> ExecuteSerializableAsync<T>(
        Func<Task<Result<T>>> operation,
        CancellationToken ct)
    {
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
            db.ChangeTracker.Clear();
            return Result<T>.Conflict(
                ApplicationErrors.GeographySync_ConcurrentChange,
                GeographySyncErrorCodes.ConcurrentChange);
        }
    }

    public async Task<GeographySaveResult> SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return GeographySaveResult.Saved;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
               {
                   SqlState: PostgresErrorCodes.UniqueViolation,
                   ConstraintName: "IX_Provinces_PostexCode" or "IX_Cities_PostexCode"
               })
        {
            return GeographySaveResult.DuplicatePostexCode;
        }
    }

    private static bool IsConcurrentMutation(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException
                {
                    SqlState: PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected
                })
            {
                return true;
            }
        }

        return false;
    }
}
