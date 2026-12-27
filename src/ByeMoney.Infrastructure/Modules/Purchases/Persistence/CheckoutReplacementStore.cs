using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class CheckoutReplacementStore(IServiceScopeFactory scopes) : ICheckoutReplacementStore
{
    public async Task<CheckoutReplacementState> DecideAsync(
        Guid buyerId,
        string scopeId,
        string requestedType,
        Guid requestedId,
        CheckoutReplaceTarget? replaceTarget,
        CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var buyer = new UserId(buyerId);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PurchaseAdvisoryLocks.LockBuyerAsync(db, buyerId, ct);

        if (await IsReplayWithoutReplacementAsync(db, buyer, scopeId, requestedType, requestedId, ct))
        {
            return new CheckoutReplacementState(Failure: null);
        }

        // خطای دائمی آزادسازی خرید قبلی غیرپرداخت‌شده نباید با رزرو تازه پوشانده شود.
        // سفارش Paid در حالت ManualReview هرگز مانع خرید جدید نیست.
        var manualReleaseBatch = await db.Set<CheckoutBatch>()
            .AsNoTracking()
            .Where(x => x.BuyerId == buyer &&
                        x.ScopeId == scopeId &&
                        x.Status != CheckoutBatchStatus.Paid &&
                        x.SyncStatus == CheckoutBatchSyncStatus.ManualReview)
            .OrderBy(x => x.UpdatedAtUtc)
            .FirstOrDefaultAsync(ct);
        if (manualReleaseBatch is not null)
        {
            return new CheckoutReplacementState(
                Result.Conflict(CartErrors.Conflict, CartErrorCodes.BatchConflict),
                BlockingBatchId: manualReleaseBatch.Id);
        }

        var activeCart = await CheckoutBatchStore.ActiveCarts(db, buyer, scopeId)
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);
        var activeBatch = await CheckoutBatchStore.ActiveBatches(db, buyer, scopeId)
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

        if (activeCart is not null && activeBatch is not null)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
        }

        if (activeCart is not null)
        {
            return await DecideReplaceActiveCartAsync(
                db, tx, buyerId, scopeId, requestedType, activeCart.Id, replaceTarget, ct);
        }

        if (activeBatch is not null)
        {
            return await DecideReplaceActiveBatchAsync(
                db, tx, buyerId, scopeId, activeBatch.Id, replaceTarget, ct);
        }

        if (replaceTarget is not null)
        {
            var closedTargetCheck = await ValidateClosedReplaceTargetAsync(db, buyer, scopeId, replaceTarget, ct);
            if (closedTargetCheck is not null)
            {
                return closedTargetCheck;
            }
        }

        var releasePendingBatch = await db.Set<CheckoutBatch>()
            .AsNoTracking()
            .Include(x => x.Groups)
            .Where(x => x.BuyerId == buyer &&
                        x.ScopeId == scopeId &&
                        x.Status != CheckoutBatchStatus.Paid &&
                        x.SyncStatus == CheckoutBatchSyncStatus.ReleasePending)
            .OrderBy(x => x.UpdatedAtUtc)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (releasePendingBatch is not null)
        {
            return new CheckoutReplacementState(Failure: null, BatchToRelease: releasePendingBatch);
        }

        var unsyncedCart = await CheckoutBatchStore.UnsyncedClosedCarts(db, buyer, scopeId)
            .AsNoTracking()
            .OrderBy(x => x.UpdatedAtUtc)
            .ThenBy(x => x.Id)
            .FirstOrDefaultAsync(ct);
        if (unsyncedCart is not null)
        {
            return new CheckoutReplacementState(Failure: null, CartToRelease: unsyncedCart);
        }

        return new CheckoutReplacementState(Failure: null);
    }

    public async Task<CheckoutReplacementState> DecideSameCartReopenAsync(
        Guid buyerId,
        string scopeId,
        Guid cartId,
        Guid? expectedReservationId,
        CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var buyer = new UserId(buyerId);

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PurchaseAdvisoryLocks.LockBuyerAsync(db, buyerId, ct);
        await PurchaseAdvisoryLocks.LockCartAsync(db, cartId, ct);

        var cart = await db.Set<Cart>()
            .SingleOrDefaultAsync(x => x.Id == cartId &&
                                       x.BuyerId == buyer &&
                                       x.ScopeId == scopeId &&
                                       x.CheckoutBatchId == null, ct);
        if (cart is null)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
        }

        if (cart.Status == CartStatus.Paid)
        {
            return expectedReservationId.HasValue && cart.ReservationId != expectedReservationId.Value
                ? new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict))
                : new CheckoutReplacementState(Failure: null);
        }

        // بازگشایی یا بستن همان سبد تنها با نسخهٔ رزرو صریحِ ارسالی کلاینت مجاز است.
        if (expectedReservationId is not { } version || version == Guid.Empty || cart.ReservationId != version)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
        }

        if (cart.Status is CartStatus.Failed or CartStatus.Expired)
        {
            return cart.Synchronized
                ? new CheckoutReplacementState(Failure: null)
                : new CheckoutReplacementState(Failure: null, CartToRelease: cart);
        }

        if (cart.Status == CartStatus.AwaitingTopUp)
        {
            if (cart.TopUpRequestId is not Guid topUpId)
            {
                return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
            }

            // LINQ قفل ردیفی ندارد؛ وضعیت شارژ نباید بین بررسی و بستن سبد تغییر کند.
            var topUp = await db.Set<TopUpRequest>()
                .FromSqlInterpolated($"SELECT * FROM \"TopUpRequests\" WHERE \"Id\" = {topUpId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (topUp is null)
            {
                return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
            }

            if (topUp.Status == TopUpStatus.Confirmed && !topUp.IsExceptionalConfirmation)
            {
                return new CheckoutReplacementState(Failure: null);
            }

            cart.Fail(expired: false);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return new CheckoutReplacementState(Failure: null, CartToRelease: cart);
        }

        if (cart.Status is CartStatus.Preparing or CartStatus.Ready)
        {
            var expired = cart.ExpiresAtUtc <= DateTime.UtcNow;
            if (expired || (cart.Status == CartStatus.Ready && !cart.CanFreezeSalesSnapshot()))
            {
                cart.Fail(expired);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
                return new CheckoutReplacementState(Failure: null, CartToRelease: cart);
            }
        }

        return new CheckoutReplacementState(Failure: null);
    }

    private static async Task<bool> IsReplayWithoutReplacementAsync(
        ApplicationDbContext db,
        UserId buyer,
        string scopeId,
        string requestedType,
        Guid requestedId,
        CancellationToken ct)
    {
        if (string.Equals(requestedType, CheckoutReplaceTarget.BatchType, StringComparison.Ordinal))
        {
            return await db.Set<CheckoutBatch>().AsNoTracking().AnyAsync(x => x.Id == requestedId, ct);
        }

        var existingCart = await db.Set<Cart>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == requestedId, ct);
        if (existingCart is null)
        {
            return false;
        }

        if (existingCart.BuyerId != buyer ||
            existingCart.ScopeId != scopeId ||
            existingCart.CheckoutBatchId.HasValue ||
            existingCart.CreatedByAdminUserId.HasValue)
        {
            return true;
        }

        return existingCart.Status is CartStatus.Preparing or CartStatus.Ready or CartStatus.AwaitingTopUp or CartStatus.Paid;
    }

    private static async Task<CheckoutReplacementState> DecideReplaceActiveCartAsync(
        ApplicationDbContext db,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        Guid buyerId,
        string scopeId,
        string requestedType,
        Guid activeCartId,
        CheckoutReplaceTarget? replaceTarget,
        CancellationToken ct)
    {
        if (replaceTarget is null ||
            !string.Equals(replaceTarget.Type, CheckoutReplaceTarget.CartType, StringComparison.Ordinal) ||
            replaceTarget.Id != activeCartId ||
            replaceTarget.QuoteVersion is not null ||
            replaceTarget.ExpectedReservationId is not { } expectedReservationId ||
            expectedReservationId == Guid.Empty)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
        }

        await PurchaseAdvisoryLocks.LockCartAsync(db, activeCartId, ct);

        var cart = await db.Set<Cart>()
            .SingleOrDefaultAsync(x => x.Id == activeCartId &&
                                       x.BuyerId == new UserId(buyerId) &&
                                       x.ScopeId == scopeId &&
                                       x.CreatedByAdminUserId == null &&
                                       x.CheckoutBatchId == null, ct);
        if (cart is null || cart.ReservationId != expectedReservationId)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
        }

        if (cart.Status == CartStatus.Paid)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
        }

        if (cart.Status is CartStatus.Failed or CartStatus.Expired)
        {
            return cart.Synchronized
                ? new CheckoutReplacementState(Failure: null)
                : new CheckoutReplacementState(Failure: null, CartToRelease: cart);
        }

        if ((replaceTarget.ExpectedStatus is not null && replaceTarget.ExpectedStatus != cart.Status.ToString()) ||
            replaceTarget.ExpectedTopUpRequestId != cart.TopUpRequestId)
        {
            return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
        }

        if (cart.Status == CartStatus.AwaitingTopUp)
        {
            if (cart.TopUpRequestId is not Guid topUpId)
            {
                return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
            }

            // LINQ قفل ردیفی ندارد؛ بررسی شارژ و بستن سبد باید زیر یک قفل انجام شود.
            var topUp = await db.Set<TopUpRequest>()
                .FromSqlInterpolated($"SELECT * FROM \"TopUpRequests\" WHERE \"Id\" = {topUpId} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (topUp is null)
            {
                return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict));
            }

            if (topUp.Status == TopUpStatus.Confirmed && !topUp.IsExceptionalConfirmation)
            {
                var confirmedCode = string.Equals(requestedType, CheckoutReplaceTarget.CartType, StringComparison.Ordinal)
                    ? CartErrorCodes.Conflict
                    : CartErrorCodes.ActiveCheckout;
                return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, confirmedCode));
            }
        }

        var shouldExpire = cart.Status is CartStatus.Preparing or CartStatus.Ready &&
                           cart.ExpiresAtUtc <= DateTime.UtcNow;
        cart.Fail(shouldExpire);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new CheckoutReplacementState(Failure: null, CartToRelease: cart);
    }

    private static async Task<CheckoutReplacementState> DecideReplaceActiveBatchAsync(
        ApplicationDbContext db,
        Microsoft.EntityFrameworkCore.Storage.IDbContextTransaction tx,
        Guid buyerId,
        string scopeId,
        Guid activeBatchId,
        CheckoutReplaceTarget? replaceTarget,
        CancellationToken ct)
    {
        if (replaceTarget is null ||
            !string.Equals(replaceTarget.Type, CheckoutReplaceTarget.BatchType, StringComparison.Ordinal) ||
            replaceTarget.Id != activeBatchId)
        {
            return new CheckoutReplacementState(
                Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                BlockingBatchId: activeBatchId);
        }

        await PurchaseAdvisoryLocks.LockCartAsync(db, activeBatchId, ct);

        var batch = await db.Set<CheckoutBatch>()
            .Include(x => x.Groups)
            .SingleOrDefaultAsync(x => x.Id == activeBatchId &&
                                       x.BuyerId == new UserId(buyerId) &&
                                       x.ScopeId == scopeId, ct);
        if (batch is null)
        {
            return new CheckoutReplacementState(
                Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                BlockingBatchId: activeBatchId);
        }

        if (batch.Status == CheckoutBatchStatus.Paid)
        {
            return new CheckoutReplacementState(
                Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                BlockingBatchId: batch.Id);
        }

        if (!batch.IsActive)
        {
            if (batch.SyncStatus == CheckoutBatchSyncStatus.ReleasePending)
            {
                return new CheckoutReplacementState(Failure: null, BatchToRelease: batch);
            }

            if (batch.SyncStatus == CheckoutBatchSyncStatus.ManualReview)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.BatchConflict),
                    BlockingBatchId: batch.Id);
            }

            return new CheckoutReplacementState(Failure: null);
        }

        if (batch.QuoteVersion != replaceTarget.QuoteVersion ||
            (replaceTarget.ExpectedStatus is not null && replaceTarget.ExpectedStatus != batch.Status.ToString()))
        {
            return new CheckoutReplacementState(
                Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                BlockingBatchId: batch.Id);
        }

        if (batch.Status == CheckoutBatchStatus.Finalizing)
        {
            return new CheckoutReplacementState(
                Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                BlockingBatchId: batch.Id);
        }

        if (batch.Status == CheckoutBatchStatus.AwaitingTopUp)
        {
            // LINQ قفل ردیفی ندارد؛ وضعیت شارژ نباید هم‌زمان با جایگزینی تغییر کند.
            var topUp = await db.Set<TopUpRequest>()
                .FromSqlInterpolated($"SELECT * FROM \"TopUpRequests\" WHERE \"CheckoutBatchId\" = {batch.Id} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            if (topUp is null)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.BatchConflict),
                    BlockingBatchId: batch.Id);
            }

            if (replaceTarget.ExpectedTopUpRequestId != topUp.Id.Value)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                    BlockingBatchId: batch.Id);
            }

            if (topUp.Status == TopUpStatus.Confirmed && !topUp.IsExceptionalConfirmation)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                    BlockingBatchId: batch.Id);
            }

            var (status, reasonCode) = BatchSettlement.CloseOutcomeForTopUp(topUp);
            batch.Close(status, reasonCode);
        }
        else
        {
            if (replaceTarget.ExpectedTopUpRequestId is not null)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                    BlockingBatchId: batch.Id);
            }

            if (batch.ExpiresAtUtc <= DateTime.UtcNow)
            {
                batch.Close(CheckoutBatchStatus.Expired, "RESERVATION_EXPIRED");
            }
            else
            {
                batch.Close(CheckoutBatchStatus.Failed, CartErrorCodes.BatchReplaced);
            }
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return new CheckoutReplacementState(Failure: null, BatchToRelease: batch);
    }

    private static async Task<CheckoutReplacementState?> ValidateClosedReplaceTargetAsync(
        ApplicationDbContext db,
        UserId buyer,
        string scopeId,
        CheckoutReplaceTarget target,
        CancellationToken ct)
    {
        if (string.Equals(target.Type, CheckoutReplaceTarget.CartType, StringComparison.Ordinal))
        {
            var cart = await db.Set<Cart>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == target.Id, ct);
            if (cart is null ||
                cart.BuyerId != buyer ||
                cart.ScopeId != scopeId ||
                cart.CreatedByAdminUserId.HasValue ||
                cart.CheckoutBatchId.HasValue ||
                cart.Status is not (CartStatus.Failed or CartStatus.Expired) ||
                target.ExpectedReservationId is not { } expectedReservationId ||
                expectedReservationId == Guid.Empty ||
                cart.ReservationId != expectedReservationId ||
                cart.TopUpRequestId != target.ExpectedTopUpRequestId)
            {
                return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
            }

            return null;
        }

        if (string.Equals(target.Type, CheckoutReplaceTarget.BatchType, StringComparison.Ordinal))
        {
            var batch = await db.Set<CheckoutBatch>()
                .AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == target.Id, ct);
            if (batch is null ||
                batch.BuyerId != buyer ||
                batch.ScopeId != scopeId ||
                batch.IsActive ||
                batch.Status == CheckoutBatchStatus.Paid ||
                batch.QuoteVersion != target.QuoteVersion)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                    BlockingBatchId: target.Id);
            }

            var topUpId = await db.Set<TopUpRequest>()
                .AsNoTracking()
                .Where(t => t.CheckoutBatchId == batch.Id)
                .Select(t => (Guid?)t.Id.Value)
                .SingleOrDefaultAsync(ct);
            if (topUpId != target.ExpectedTopUpRequestId)
            {
                return new CheckoutReplacementState(
                    Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout),
                    BlockingBatchId: target.Id);
            }

            return null;
        }

        return new CheckoutReplacementState(Result.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout));
    }
}
