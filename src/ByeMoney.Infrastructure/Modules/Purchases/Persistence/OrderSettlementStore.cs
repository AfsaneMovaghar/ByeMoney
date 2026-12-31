using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.Settlements.DTOs;
using ByeMoney.Application.Modules.Purchases.Settlements.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class OrderSettlementStore(ApplicationDbContext db) : IOrderSettlementStore
{
    public async Task<IReadOnlySet<string>> GetSettledOrderIdsAsync(string scopeId, CancellationToken ct)
    {
        var periodIds = db.Set<OrderSettlementPeriod>().AsNoTracking()
            .Where(period => period.ScopeId == scopeId)
            .Select(period => period.Id);
        var orderIds = await db.Set<OrderSettlementItem>()
            .AsNoTracking()
            .Where(item => periodIds.Contains(item.PeriodId))
            .Select(x => x.OrderId)
            .ToListAsync(ct);

        return orderIds.ToHashSet(StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<Guid, PaymentShares>> GetShippingPaymentsAsync(
        IReadOnlyCollection<Guid> cartIds, CancellationToken ct)
    {
        if (cartIds.Count == 0)
        {
            return new Dictionary<Guid, PaymentShares>();
        }

        // تراکنش پرداخت سبد همان شناسهٔ سبد است؛ بدهی ارسال مرجع خود سبد دارد و بدهی اقلام مرجع شناسهٔ خرید (D08).
        var debits = await db.Set<LedgerEntry>()
            .AsNoTracking()
            .Where(x => cartIds.Contains(x.TransactionId) &&
                x.ReferenceType == LedgerReferenceType.Purchase &&
                x.Amount < 0)
            .Select(x => new { x.TransactionId, x.ReferenceId, x.BalanceType, x.Amount })
            .ToListAsync(ct);

        return debits
            .Where(x => x.ReferenceId == x.TransactionId.ToString())
            .GroupBy(x => x.TransactionId)
            .ToDictionary(
                group => group.Key,
                group => new PaymentShares(
                    -group.Where(x => x.BalanceType == LedgerBalanceType.Regular).Sum(x => x.Amount),
                    -group.Where(x => x.BalanceType == LedgerBalanceType.Gift).Sum(x => x.Amount)));
    }

    public async Task<bool> TryAddAsync(OrderSettlementPeriod period, CancellationToken ct)
    {
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var cartIds = await ResolveCartIdsAsync(period.Items, ct);

            // هم‌ترازسازی با قفل سبد در لغو، تحویل و برگشت مرسولهٔ بسته‌شده (D10) تا سفارش هم‌زمان تسویه و برگشت نشود.
            foreach (var cartId in cartIds)
            {
                await PurchaseAdvisoryLocks.LockCartAsync(db, cartId, ct);
            }

            if (cartIds.Length > 0 && await HasSettlementBlockerAsync(cartIds, ct))
            {
                db.ChangeTracker.Clear();
                return false;
            }

            db.Add(period);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
            ConstraintName: OrderSettlementItemConfiguration.PrimaryKeyName
        })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    private async Task<Guid[]> ResolveCartIdsAsync(IReadOnlyCollection<OrderSettlementItem> items, CancellationToken ct)
    {
        var cartIds = new HashSet<Guid>();
        var purchaseIds = new List<PhysicalProductPurchaseId>();

        foreach (var item in items)
        {
            if (!OrderIdFormat.TryParse(item.OrderId, out var source, out var id))
            {
                continue;
            }

            if (source == OrderSourceType.Cart)
            {
                cartIds.Add(id);
            }
            else if (source == OrderSourceType.Purchase)
            {
                purchaseIds.Add(new PhysicalProductPurchaseId(id));
            }
        }

        if (purchaseIds.Count > 0)
        {
            var resolved = await db.Set<PhysicalProductPurchase>()
                .AsNoTracking()
                .Where(x => purchaseIds.Contains(x.Id))
                .Select(x => x.CartId)
                .ToListAsync(ct);
            foreach (var cartId in resolved)
            {
                cartIds.Add(cartId);
            }
        }

        return cartIds.OrderBy(x => x).ToArray();
    }

    private async Task<bool> HasSettlementBlockerAsync(Guid[] cartIds, CancellationToken ct) =>
        await db.Set<ClosedParcelRefund>().AnyAsync(x => cartIds.Contains(x.CartId), ct) ||
        await db.Set<PhysicalProductPurchase>().AnyAsync(x =>
            cartIds.Contains(x.CartId) &&
            x.CancelledQuantity < x.Quantity &&
            (x.DeliveryStatus == PhysicalDeliveryStatus.Preparing ||
             x.ClosedParcelRefundedAtUtc != null ||
             (x.CarrierReturnedAtUtc != null && x.CarrierReturnResolution != CarrierReturnResolution.DeliveryConfirmed) ||
             (x.CarrierAlertCode != null && x.CarrierAlertResolution != CarrierReturnResolution.DeliveryConfirmed)), ct);

    public Task<OrderSettlementPeriodResponse?> FindPeriodAsync(Guid periodId, string scopeId, CancellationToken ct)
    {
        var id = new OrderSettlementPeriodId(periodId);
        var periods = db.Set<OrderSettlementPeriod>()
            .AsNoTracking()
            .Where(x => x.Id == id && x.ScopeId == scopeId);

        return Project(periods).SingleOrDefaultAsync(ct);
    }

    public async Task<PurchasePage<OrderSettlementPeriodResponse>> GetPeriodsAsync(
        int page, int pageSize, string scopeId, CancellationToken ct)
    {
        var periods = db.Set<OrderSettlementPeriod>().AsNoTracking().Where(period => period.ScopeId == scopeId);
        var totalCount = await periods.CountAsync(ct);
        var items = await (
                from period in periods
                join user in db.Set<User>().AsNoTracking() on period.ClosedByUserId equals user.Id
                orderby period.CreatedAtUtc descending, period.Id descending
                select new OrderSettlementPeriodResponse(
                    period.Id.Value,
                    period.Title,
                    period.Note,
                    period.OrderCount,
                    period.TotalRegularNetAmountInNoor,
                    period.TotalGiftNetAmountInNoor,
                    period.TotalNetAmountInNoor,
                    user.ExternalUserId,
                    period.CreatedAtUtc,
                    period.ScopeId))
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        return new PurchasePage<OrderSettlementPeriodResponse>(items, page, pageSize, totalCount);
    }

    public Task<bool> PeriodExistsAsync(Guid periodId, string scopeId, CancellationToken ct)
    {
        var id = new OrderSettlementPeriodId(periodId);
        return db.Set<OrderSettlementPeriod>().AnyAsync(x => x.Id == id && x.ScopeId == scopeId, ct);
    }

    public async Task<PurchasePage<SettlementOrderResponse>> GetPeriodOrdersAsync(
        Guid periodId, int page, int pageSize, string scopeId, CancellationToken ct)
    {
        var id = new OrderSettlementPeriodId(periodId);
        if (!await PeriodExistsAsync(periodId, scopeId, ct))
        {
            return new PurchasePage<SettlementOrderResponse>([], page, pageSize, 0);
        }

        var orders = db.Set<OrderSettlementItem>()
            .AsNoTracking()
            .Where(x => x.PeriodId == id);

        var totalCount = await orders.CountAsync(ct);
        var items = await orders
            .OrderBy(x => x.OrderCreatedAtUtc)
            .ThenBy(x => x.OrderId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new SettlementOrderResponse(
                x.OrderId,
                x.SourceType,
                x.BuyerExternalUserId,
                x.OrderCreatedAtUtc,
                x.RegularNetAmountInNoor,
                x.GiftNetAmountInNoor,
                x.NetAmountInNoor))
            .ToListAsync(ct);

        return new PurchasePage<SettlementOrderResponse>(items, page, pageSize, totalCount);
    }

    private IQueryable<OrderSettlementPeriodResponse> Project(IQueryable<OrderSettlementPeriod> periods) =>
        from period in periods
        join user in db.Set<User>().AsNoTracking() on period.ClosedByUserId equals user.Id
        select new OrderSettlementPeriodResponse(
            period.Id.Value,
            period.Title,
            period.Note,
            period.OrderCount,
            period.TotalRegularNetAmountInNoor,
            period.TotalGiftNetAmountInNoor,
            period.TotalNetAmountInNoor,
            user.ExternalUserId,
            period.CreatedAtUtc,
            period.ScopeId);
}
