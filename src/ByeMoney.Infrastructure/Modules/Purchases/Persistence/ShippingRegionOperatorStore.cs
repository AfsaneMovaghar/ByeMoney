using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ShippingRegionOperatorStore(ApplicationDbContext db) : IShippingRegionOperatorStore
{
    private const int MaxCandidates = 50;

    public Task<bool> RegionExistsAsync(ShippingRegionId regionId, string sellerId, CancellationToken ct) =>
        db.Set<ShippingRegion>()
            .AsNoTracking()
            .AnyAsync(r => r.Id == regionId && r.SellerId == sellerId, ct);

    public Task<User?> GetUserAsync(UserId userId, CancellationToken ct) =>
        db.Set<User>()
            .AsNoTracking()
            .SingleOrDefaultAsync(u => u.Id == userId, ct);

    public Task<bool> AssignmentExistsAsync(ShippingRegionId regionId, UserId userId, CancellationToken ct) =>
        db.Set<ShippingRegionOperator>()
            .AsNoTracking()
            .AnyAsync(a => a.RegionId == regionId && a.UserId == userId, ct);

    public Task<ShippingRegionOperator?> GetAssignmentAsync(
        ShippingRegionId regionId,
        UserId userId,
        CancellationToken ct) =>
        db.Set<ShippingRegionOperator>()
            .SingleOrDefaultAsync(a => a.RegionId == regionId && a.UserId == userId, ct);

    public async Task<IReadOnlyList<ShippingRegionOperatorResponse>> ListOperatorsAsync(
        ShippingRegionId regionId,
        string sellerId,
        CancellationToken ct)
    {
        var rows = await db.Set<ShippingRegionOperator>()
            .AsNoTracking()
            .Where(a => a.RegionId == regionId && a.SellerId == sellerId)
            .Join(
                db.Set<User>().AsNoTracking(),
                a => a.UserId,
                u => u.Id,
                (a, u) => new
                {
                    a.RegionId,
                    a.UserId,
                    u.ExternalUserId,
                    u.FirstName,
                    u.LastName,
                    u.Phone,
                    u.IsActive,
                    a.AssignedAtUtc
                })
            .OrderByDescending(x => x.AssignedAtUtc)
            .ToListAsync(ct);

        return rows
            .Select(x =>
            {
                var fullName = $"{x.FirstName} {x.LastName}".Trim();
                return new ShippingRegionOperatorResponse(
                    x.RegionId.Value,
                    x.UserId.Value,
                    x.ExternalUserId,
                    string.IsNullOrWhiteSpace(fullName) ? null : fullName,
                    x.Phone,
                    x.IsActive,
                    x.AssignedAtUtc);
            })
            .ToArray();
    }

    public async Task<IReadOnlyList<ShippingRegionOperatorCandidateResponse>> ListCandidatesAsync(
        string? search,
        CancellationToken ct)
    {
        var query = db.Set<User>()
            .AsNoTracking()
            .Where(u => u.IsActive);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToLowerInvariant();
            query = query.Where(u =>
                u.ExternalUserId.ToLower().Contains(term)
                || (u.Phone != null && u.Phone.Contains(term))
                || ((u.FirstName ?? "") + " " + (u.LastName ?? "")).ToLower().Contains(term));
        }

        var users = await query
            .OrderBy(u => u.ExternalUserId)
            .Take(MaxCandidates)
            .Select(u => new
            {
                u.Id,
                u.ExternalUserId,
                u.FirstName,
                u.LastName,
                u.Phone
            })
            .ToListAsync(ct);

        if (users.Count == 0)
        {
            return [];
        }

        var userIds = users.Select(u => u.Id).ToArray();
        var rolesByUser = await db.Set<UserRole>()
            .AsNoTracking()
            .Where(ur => userIds.Contains(ur.UserId) && ur.Role != null)
            .Select(ur => new { ur.UserId, RoleName = ur.Role!.Name })
            .ToListAsync(ct);

        var roleLookup = rolesByUser
            .GroupBy(x => x.UserId)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g.Select(x => x.RoleName).Distinct(StringComparer.Ordinal).OrderBy(x => x).ToArray());

        return users
            .Select(u =>
            {
                var fullName = $"{u.FirstName} {u.LastName}".Trim();
                roleLookup.TryGetValue(u.Id, out var roles);
                return new ShippingRegionOperatorCandidateResponse(
                    u.Id.Value,
                    u.ExternalUserId,
                    string.IsNullOrWhiteSpace(fullName) ? null : fullName,
                    u.Phone,
                    roles ?? []);
            })
            .ToArray();
    }

    public void Add(ShippingRegionOperator assignment) => db.Set<ShippingRegionOperator>().Add(assignment);

    public void Remove(ShippingRegionOperator assignment) => db.Set<ShippingRegionOperator>().Remove(assignment);

    public async Task<ShippingRegionOperatorSaveResult> SaveChangesAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return ShippingRegionOperatorSaveResult.Saved;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return ShippingRegionOperatorSaveResult.DuplicateAssignment;
        }
    }
}
