using System.Data;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class CheckoutBatchStore(ApplicationDbContext db) : ICheckoutBatchStore
{
    private const int RecoveryPageSize = 100;

    public async Task<Result<CheckoutBatch>> CreateAsync(CheckoutBatch batch, CancellationToken ct)
    {
        if (batch.Status != CheckoutBatchStatus.Preparing)
        {
            throw new InvalidOperationException("New checkout batches must be preparing.");
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PurchaseAdvisoryLocks.LockBuyerPrepareAsync(db, batch.BuyerId.Value, ct);
        await PurchaseAdvisoryLocks.LockBuyerAsync(db, batch.BuyerId.Value, ct);
        var existing = await Batches().SingleOrDefaultAsync(x => x.Id == batch.Id, ct);
        if (existing is not null)
        {
            return existing.Matches(batch)
                ? Result<CheckoutBatch>.Success(existing)
                : Result<CheckoutBatch>.Conflict(CartErrors.Conflict, CartErrorCodes.BatchConflict);
        }

        if (await ActiveCarts(db, batch.BuyerId, batch.ScopeId).AnyAsync(ct) ||
            await ActiveBatches(db, batch.BuyerId, batch.ScopeId).AnyAsync(ct) ||
            await ReleaseBlockedBatches(db, batch.BuyerId, batch.ScopeId).AnyAsync(ct))
        {
            return Result<CheckoutBatch>.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout);
        }

        // پیش از تأیید آزادسازی سبد بستهٔ قبلی، ثبت خرید گروهی تازه مجاز نیست.
        if (await UnsyncedClosedCarts(db, batch.BuyerId, batch.ScopeId).AnyAsync(ct))
        {
            return Result<CheckoutBatch>.Failure(CartErrors.Unavailable, CartErrorCodes.BatchUnavailable);
        }

        db.Add(batch);
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return Result<CheckoutBatch>.Success(batch);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: "PK_CheckoutBatches" or "IX_CheckoutBatches_Active_BuyerId_ScopeId"
            })
        {
            db.Entry(batch).State = EntityState.Detached;
            return Result<CheckoutBatch>.Conflict(CartErrors.Conflict, CartErrorCodes.BatchConflict);
        }
    }

    public Task<CheckoutBatchRead?> FindAsync(Guid id, Guid buyerId, string scopeId, CancellationToken ct) =>
        ReadOneAsync(OwnedBatches(buyerId, scopeId).Where(x => x.Id == id), ct);

    public Task<CheckoutBatchRead?> FindByTopUpAsync(Guid topUpId, Guid buyerId, string scopeId, CancellationToken ct) =>
        ReadOneAsync(OwnedBatches(buyerId, scopeId).Where(x => db.Set<TopUpRequest>().Any(t =>
            t.Id == new TopUpRequestId(topUpId) && t.CheckoutBatchId == x.Id)), ct);

    public Task<CheckoutBatchRead?> FindActiveAsync(Guid buyerId, string scopeId, CancellationToken ct) =>
        ReadOneAsync(ActiveBatches(db, new UserId(buyerId), scopeId), ct);

    public async Task<IReadOnlyList<CheckoutBatchRead>> GetPendingAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var batches = await Batches()
            .Where(x => x.NextAttemptAtUtc == null || x.NextAttemptAtUtc <= now)
            .Where(x => x.SyncStatus == CheckoutBatchSyncStatus.CommitPending ||
                        x.SyncStatus == CheckoutBatchSyncStatus.ReleasePending ||
                        x.Status == CheckoutBatchStatus.Preparing ||
                        x.Status == CheckoutBatchStatus.Finalizing ||
                        (x.Status == CheckoutBatchStatus.Ready && x.ExpiresAtUtc <= now) ||
                        (x.Status == CheckoutBatchStatus.AwaitingTopUp &&
                            (x.ExpiresAtUtc <= now || db.Set<TopUpRequest>().Any(t =>
                                t.CheckoutBatchId == x.Id && (t.Status != TopUpStatus.Pending || t.ReviewCaseId != null)))))
            .OrderBy(x => x.UpdatedAtUtc)
            .ThenBy(x => x.Id)
            .Take(RecoveryPageSize)
            .ToListAsync(ct);

        return await LoadRelatedAsync(batches, ct);
    }

    internal static IQueryable<CheckoutBatch> ActiveBatches(ApplicationDbContext db, UserId buyerId, string scopeId) =>
        db.Set<CheckoutBatch>().Where(x => x.BuyerId == buyerId && x.ScopeId == scopeId &&
            (x.Status == CheckoutBatchStatus.Preparing || x.Status == CheckoutBatchStatus.Ready ||
             x.Status == CheckoutBatchStatus.AwaitingTopUp || x.Status == CheckoutBatchStatus.Finalizing));

    internal static IQueryable<CheckoutBatch> ReleaseBlockedBatches(ApplicationDbContext db, UserId buyerId, string scopeId) =>
        db.Set<CheckoutBatch>().Where(x => x.BuyerId == buyerId && x.ScopeId == scopeId &&
            x.Status != CheckoutBatchStatus.Paid &&
            (x.SyncStatus == CheckoutBatchSyncStatus.ReleasePending ||
             x.SyncStatus == CheckoutBatchSyncStatus.ManualReview));

    internal static IQueryable<Cart> ActiveCarts(ApplicationDbContext db, UserId buyerId, string scopeId) =>
        db.Set<Cart>().Where(x => x.BuyerId == buyerId && x.ScopeId == scopeId &&
            x.CreatedByAdminUserId == null &&
            (x.Status == CartStatus.Preparing || x.Status == CartStatus.Ready ||
             x.Status == CartStatus.AwaitingTopUp));

    internal static IQueryable<Cart> UnsyncedClosedCarts(ApplicationDbContext db, UserId buyerId, string scopeId) =>
        db.Set<Cart>().Where(x => x.BuyerId == buyerId && x.ScopeId == scopeId &&
            x.CreatedByAdminUserId == null &&
            x.CheckoutBatchId == null &&
            !x.Synchronized &&
            (x.Status == CartStatus.Failed || x.Status == CartStatus.Expired));

    private IQueryable<CheckoutBatch> Batches() => db.Set<CheckoutBatch>().AsNoTracking().Include(x => x.Groups);

    private IQueryable<CheckoutBatch> OwnedBatches(Guid buyerId, string scopeId) =>
        Batches().Where(x => x.BuyerId == new UserId(buyerId) && x.ScopeId == scopeId);

    private async Task<CheckoutBatchRead?> ReadOneAsync(IQueryable<CheckoutBatch> query, CancellationToken ct)
    {
        // وضعیت والد، شارژ و سفارش‌ها باید از یک نمای ثابت آخرین تراکنش خوانده شوند.
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var batch = await query.AsNoTracking().Include(x => x.Groups).SingleOrDefaultAsync(ct);
        var result = batch is null ? null : (await LoadRelatedAsync([batch], ct))[0];
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<CheckoutBatchRead[]> LoadRelatedAsync(IReadOnlyList<CheckoutBatch> batches, CancellationToken ct)
    {
        if (batches.Count == 0)
        {
            return [];
        }

        var batchIds = batches.Select(x => (Guid?)x.Id).ToArray();
        var topUps = await db.Set<TopUpRequest>().AsNoTracking()
            .Where(x => batchIds.Contains(x.CheckoutBatchId))
            .ToDictionaryAsync(x => x.CheckoutBatchId!.Value, ct);
        var paidIds = batches.Where(x => x.Status == CheckoutBatchStatus.Paid).Select(x => (Guid?)x.Id).ToArray();
        var orders = await db.Set<Cart>().AsNoTracking()
            .Where(x => paidIds.Contains(x.CheckoutBatchId))
            .OrderBy(x => x.Id)
            .ToListAsync(ct);
        var ordersByBatch = orders.ToLookup(x => x.CheckoutBatchId!.Value);
        return batches.Select(x => new CheckoutBatchRead(x, topUps.GetValueOrDefault(x.Id),
            ordersByBatch[x.Id].ToArray())).ToArray();
    }
}

