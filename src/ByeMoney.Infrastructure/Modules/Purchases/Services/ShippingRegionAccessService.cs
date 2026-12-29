using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ByeMoney.Infrastructure.Modules.Purchases.Services;

/// <summary>
/// تشخیص محدودهٔ دسترسی منطقه‌ای کاربر جاری بر پایهٔ نقش و جدول <see cref="ShippingRegionOperator"/>.
/// مدیر کل (<see cref="RoleNames.Admin"/>) یا کاربری که هرگز انتساب منطقه‌ای نداشته، غیرمحدود است.
/// سابقهٔ انتساب، حتی پس از لغو همهٔ انتساب‌ها، کاربر را محدود نگه می‌دارد.
/// </summary>
public sealed class ShippingRegionAccessService(
    ApplicationDbContext db,
    ICurrentUserService currentUser) : IShippingRegionAccessService
{
    public async Task<ShippingRegionAccessScope> GetScopeAsync(CancellationToken ct)
    {
        var rawUserId = currentUser.UserId;
        if (!rawUserId.HasValue || rawUserId.Value == Guid.Empty)
        {
            return ShippingRegionAccessScope.Unrestricted;
        }

        var userId = new UserId(rawUserId.Value);

        var isFullAdmin = await db.Set<UserRole>()
            .AsNoTracking()
            .AnyAsync(ur => ur.UserId == userId && ur.Role != null && ur.Role.Name == RoleNames.Admin, ct);

        if (isFullAdmin)
        {
            return ShippingRegionAccessScope.Unrestricted;
        }

        var assignments = await db.Set<ShippingRegionOperator>()
            .AsNoTracking()
            .Where(a => a.UserId == userId && a.SellerId == FinancialScope.TarheElahi)
            .Select(a => new { a.RegionId, a.IsActive })
            .ToListAsync(ct);

        if (assignments.Count == 0)
        {
            return ShippingRegionAccessScope.Unrestricted;
        }

        return new ShippingRegionAccessScope(
            IsRestricted: true,
            AllowedRegionIds: assignments.Where(a => a.IsActive).Select(a => a.RegionId.Value).ToHashSet());
    }

    public async Task EnsureCanAccessRegionAsync(Guid? regionId, CancellationToken ct)
    {
        var scope = await GetScopeAsync(ct);
        if (!scope.CanAccessRegion(regionId))
        {
            throw new ForbiddenAccessException(
                ApplicationErrors.ShippingRegionAccess_Denied,
                ShippingOriginErrorCodes.RegionAccessDenied);
        }
    }

    public async Task EnsureUnrestrictedAsync(CancellationToken ct)
    {
        var scope = await GetScopeAsync(ct);
        if (scope.IsRestricted)
        {
            throw new ForbiddenAccessException(
                ApplicationErrors.ShippingRegionAccess_ManagementForbidden,
                ShippingOriginErrorCodes.RegionManagementForbidden);
        }
    }
}
