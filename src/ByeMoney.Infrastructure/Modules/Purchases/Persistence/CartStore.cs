using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Application.Modules.Wallet.Commands.CreateTopUpRequest;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class CartStore(IServiceScopeFactory scopes) : ICartStore
{
    private async Task<T> Run<T>(Func<IServiceProvider, ApplicationDbContext, Task<T>> action)
    {
        using var scope = scopes.CreateScope();
        return await action(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }

    private static Task Lock(ApplicationDbContext db, Guid id, CancellationToken ct) =>
        PurchaseAdvisoryLocks.LockCartAsync(db, id, ct);

    private static Task LockBuyer(ApplicationDbContext db, Guid id, CancellationToken ct) =>
        PurchaseAdvisoryLocks.LockBuyerAsync(db, id, ct);

    public Task<Cart?> FindAsync(Guid id, Guid buyerId, CancellationToken ct) =>
        Run((_, db) => db.Set<Cart>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct));

    public Task<Cart?> FindActiveAsync(Guid buyerId, string scopeId, CancellationToken ct) =>
        Run((_, db) => db.Set<Cart>()
            .AsNoTracking()
            .Where(x =>
                x.BuyerId == new UserId(buyerId) &&
                x.ScopeId == scopeId &&
                x.CreatedByAdminUserId == null &&
                (x.Status == CartStatus.Preparing ||
                 x.Status == CartStatus.Ready ||
                 x.Status == CartStatus.AwaitingTopUp))
            .OrderByDescending(x => x.UpdatedAtUtc)
            .FirstOrDefaultAsync(ct));

    public Task<Cart?> FindByTopUpAsync(Guid topUpId, Guid buyerId, CancellationToken ct) =>
        Run((_, db) => db.Set<Cart>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.BuyerId == new UserId(buyerId) &&
                db.Set<TopUpRequest>().Any(t => t.Id == new TopUpRequestId(topUpId) && t.CartId == x.Id), ct));

    public async Task<IAsyncDisposable> AcquireBuyerPrepareLockAsync(Guid buyerId, CancellationToken ct)
    {
        var scope = scopes.CreateScope();
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var tx = await db.Database.BeginTransactionAsync(ct);
            await PurchaseAdvisoryLocks.LockBuyerPrepareAsync(db, buyerId, ct);
            return new BuyerPrepareLockLease(scope, tx);
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    public async Task<Result<Cart>> CreateAsync(Cart cart, CancellationToken ct)
    {
        try
        {
            return await Run(async (_, db) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await LockBuyer(db, cart.BuyerId.Value, ct);
                await Lock(db, cart.Id, ct);

                var existing = await db.Set<Cart>().FindAsync([cart.Id], ct);
                if (existing is not null)
                {
                    return existing.CheckoutBatchId is null && existing.BuyerId == cart.BuyerId &&
                           existing.ScopeId == cart.ScopeId &&
                           existing.Matches(cart.RequestedItemSignatures, cart.CouponCode) &&
                           existing.HasSameAdminOrder(cart)
                        ? Result<Cart>.Success(existing)
                        : Conflict();
                }

                if (cart.CreatedByAdminUserId is null)
                {
                    if (await CheckoutBatchStore.ActiveBatches(db, cart.BuyerId, cart.ScopeId).AnyAsync(ct) ||
                        await CheckoutBatchStore.ReleaseBlockedBatches(db, cart.BuyerId, cart.ScopeId).AnyAsync(ct))
                    {
                        return Result<Cart>.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout);
                    }

                    // پیش از تأیید آزادسازی سبد بستهٔ قبلی، ساخت سبد تازه مجاز نیست.
                    if (await CheckoutBatchStore.UnsyncedClosedCarts(db, cart.BuyerId, cart.ScopeId).AnyAsync(ct))
                    {
                        return Result<Cart>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
                    }
                }

                db.Add(cart);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                return Result<Cart>.Success(cart);
            });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict();
        }
    }

    public Task<Result<Cart>> CancelAsync(Guid id, Guid buyerId, CancellationToken ct) => Run(async (_, db) =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBuyer(db, buyerId, ct);
        await Lock(db, id, ct);

        var cart = await db.Set<Cart>().SingleOrDefaultAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
        if (cart is null)
        {
            return Result<Cart>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound);
        }

        if (cart.Status is CartStatus.Preparing or CartStatus.Ready)
        {
            cart.Fail();
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        return Result<Cart>.Success(cart);
    });

    public Task<Result<Cart>> CloseReplacedCartAsync(
        Guid id,
        Guid buyerId,
        Guid reservationId,
        bool expired,
        CancellationToken ct) => Run(async (_, db) =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBuyer(db, buyerId, ct);
        await Lock(db, id, ct);

        var cart = await db.Set<Cart>().SingleOrDefaultAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
        if (cart is null)
        {
            return Result<Cart>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound);
        }

        // سبد پرداخت‌شده یا بسته‌شده هرگز به Failed بازنویسی نمی‌شود؛ به‌عنوان غیرفعال تلقی می‌گردد.
        if (cart.Status is CartStatus.Paid or CartStatus.Failed or CartStatus.Expired)
        {
            return Result<Cart>.Success(cart);
        }

        if (cart.CreatedByAdminUserId.HasValue || cart.ReservationId != reservationId)
        {
            return Conflict();
        }

        var shouldExpire = expired &&
            cart.Status is CartStatus.Preparing or CartStatus.Ready &&
            cart.ExpiresAtUtc <= DateTime.UtcNow;
        cart.Fail(shouldExpire);
        cart.RecordSynchronization(true, null);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Result<Cart>.Success(cart);
    });

    public async Task<Result<Cart>> ReopenAsync(Guid id, Guid buyerId, Guid reservationId, CancellationToken ct)
    {
        try
        {
            return await Run(async (_, db) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await LockBuyer(db, buyerId, ct);
                await Lock(db, id, ct);

                var cart = await db.Set<Cart>().SingleAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
                if (cart.ReservationId != reservationId)
                {
                    return Conflict();
                }

                if (cart.Status is not (CartStatus.Failed or CartStatus.Expired) || !cart.Synchronized)
                {
                    return Conflict();
                }

                if (cart.TopUpRequestId is Guid topUpId)
                {
                    var topUp = await db.Set<TopUpRequest>().FindAsync([new TopUpRequestId(topUpId)], ct);
                    if (topUp?.Status is not (TopUpStatus.Pending or TopUpStatus.UnderReview or TopUpStatus.Rejected or TopUpStatus.Confirmed or TopUpStatus.Unresolved or TopUpStatus.ManuallyRefunded))
                    {
                        return Conflict();
                    }
                }

                if (cart.CreatedByAdminUserId is null)
                {
                    if (await CheckoutBatchStore.ActiveBatches(db, cart.BuyerId, cart.ScopeId).AnyAsync(ct) ||
                        await CheckoutBatchStore.ReleaseBlockedBatches(db, cart.BuyerId, cart.ScopeId).AnyAsync(ct))
                    {
                        return Result<Cart>.Conflict(CartErrors.Conflict, CartErrorCodes.ActiveCheckout);
                    }

                    // پیش از تأیید آزادسازی سبد بستهٔ قبلی، بازگشایی سبد دیگر مجاز نیست.
                    if (await CheckoutBatchStore.UnsyncedClosedCarts(db, cart.BuyerId, cart.ScopeId).AnyAsync(ct))
                    {
                        return Result<Cart>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
                    }
                }

                cart.Reopen();
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                return Result<Cart>.Success(cart);
            });
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict();
        }
    }

    public Task<Cart> SetQuoteAsync(Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items, Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(id, buyerId, items, 0m, null, null, null, null, null, reservationId, ct);

    public Task<Cart> SetQuoteAsync(Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items, decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress, Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress, null, null, null, reservationId, ct);

    public Task<Cart> SetQuoteAsync(Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items, decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress, string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId, Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress, shippingOriginId, shippingOriginLabel, shippingOriginCityId, null, null, reservationId, ct);

    public Task<Cart> SetQuoteAsync(
        Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress,
        string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId,
        decimal? packagingAmountInNoor, decimal? estimatedCarrierCostIrr,
        Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(
            id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress,
            shippingOriginId, shippingOriginLabel, shippingOriginCityId,
            packagingAmountInNoor, estimatedCarrierCostIrr, false, reservationId, ct);

    public Task<Cart> SetQuoteAsync(
        Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress,
        string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId,
        decimal? packagingAmountInNoor, decimal? estimatedCarrierCostIrr,
        bool requestPostexPackaging,
        Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(
            id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress,
            shippingOriginId, shippingOriginLabel, shippingOriginCityId,
            packagingAmountInNoor, estimatedCarrierCostIrr, requestPostexPackaging, null, reservationId, ct);

    public Task<Cart> SetQuoteAsync(
        Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress,
        string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId,
        decimal? packagingAmountInNoor, decimal? estimatedCarrierCostIrr,
        bool requestPostexPackaging,
        CartShippingSnapshot? shippingSnapshot,
        Guid reservationId, CancellationToken ct) => Run(async (_, db) =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await Lock(db, id, ct);

        var cart = await db.Set<Cart>().SingleAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
        if (cart.ReservationId == reservationId)
        {
            cart.SetQuote(
                items, shippingAmountInNoor, shippingRuleLabel, shippingAddress,
                shippingOriginId, shippingOriginLabel, shippingOriginCityId,
                packagingAmountInNoor, estimatedCarrierCostIrr, requestPostexPackaging, shippingSnapshot);
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        return cart;
    });

    public Task<Result<Cart>> PayAsync(
        Guid id,
        Guid buyerId,
        Guid reservationId,
        CancellationToken ct,
        decimal? referenceRate = null) =>
        PayAsync(id, buyerId, reservationId, ct, referenceRate, null);

    public async Task<Result<Cart>> PayAsync(
        Guid id,
        Guid buyerId,
        Guid reservationId,
        CancellationToken ct,
        decimal? referenceRate,
        decimal? expectedTotalInNoor)
    {
        try
        {
            return await Run(async (sp, db) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(ct);
                await LockBuyer(db, buyerId, ct);
                await Lock(db, id, ct);

                var cart = await db.Set<Cart>().SingleAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
                if ((cart.FactsSelection is not null || expectedTotalInNoor.HasValue) &&
                    !cart.MatchesPaymentQuote(reservationId, expectedTotalInNoor))
                {
                    return Result<Cart>.Conflict(CartErrors.StaleQuote, CartErrorCodes.StaleQuote);
                }

                if (cart.Status == CartStatus.Paid)
                {
                    return Result<Cart>.Success(cart);
                }

                if (cart.ReservationId != reservationId)
                {
                    return Conflict();
                }

                if (cart.Status is not (CartStatus.Ready or CartStatus.AwaitingTopUp))
                {
                    return Conflict();
                }

                if (cart.Status == CartStatus.Ready && cart.ExpiresAtUtc <= DateTime.UtcNow)
                {
                    return Conflict();
                }

                if (cart.TopUpRequestId is Guid topUpId)
                {
                    var topUp = await db.Set<TopUpRequest>().FindAsync([new TopUpRequestId(topUpId)], ct);
                    if (topUp?.Status != TopUpStatus.Confirmed || topUp.IsExceptionalConfirmation || topUp.CheckoutBatchId.HasValue)
                    {
                        return Conflict();
                    }
                }

                var buyer = new UserId(buyerId);
                var active = await db.Set<User>().AnyAsync(x => x.Id == buyer && x.IsActive, ct);
                if (!active)
                {
                    return Conflict();
                }

                var productIds = cart.Items
                    .Where(x => x.ItemType != ProductItemType.Product)
                    .Select(x => x.ExternalItemId)
                    .ToArray();
                var parentIds = cart.Items
                    .Where(x => x.ItemType == ProductItemType.CourseChapter && !string.IsNullOrEmpty(x.ParentExternalId))
                    .Select(x => x.ParentExternalId!)
                    .Distinct()
                    .ToArray();

                var purchaseQuery = db.Set<CoursePurchase>().Where(x => x.BuyerId == buyer);
                var alreadyPurchased = productIds.Length > 0 && (parentIds.Length > 0
                    ? await purchaseQuery.AnyAsync(x =>
                        productIds.Contains(x.Snapshot.ExternalProductId) ||
                        (x.Snapshot.ItemType == ProductItemType.Course && parentIds.Contains(x.Snapshot.ExternalProductId)), ct)
                    : await purchaseQuery.AnyAsync(x =>
                        productIds.Contains(x.Snapshot.ExternalProductId), ct));

                if (alreadyPurchased)
                {
                    return Conflict();
                }

                var provisioning = sp.GetRequiredService<IUserWalletProvisioningService>();
                var provisioned = await provisioning.GetOrCreateUserWalletAsync(buyer, cart.ScopeId, ct);

                if (!cart.CanFreezeSalesSnapshot())
                {
                    return Result<Cart>.Failure(CartErrors.StaleQuote, CartErrorCodes.StaleQuote);
                }

                if (provisioned.Wallet.TotalBalance < cart.Total)
                {
                    return Result<Cart>.Failure(CartErrors.InsufficientBalance, CartErrorCodes.InsufficientBalance);
                }

                var system = cart.Total > 0 ? await provisioning.GetOrCreateSystemAccountAsync(cart.ScopeId, ct) : null;
                var payment = CartPayment.Apply(cart, provisioned, system, referenceRate);
                db.AddRange(payment.Purchases);
                db.AddRange(payment.PhysicalPurchases);
                db.AddRange(payment.LedgerEntries);
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);

                return Result<Cart>.Success(cart);
            });
        }
        catch (DbUpdateConcurrencyException)
        {
            return Conflict();
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Conflict();
        }
        catch (DomainException)
        {
            return Conflict();
        }
    }

    private static Result<Cart> Conflict() =>
        Result<Cart>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);

    public Task<Result<CreateTopUpRequestResponse>> CreateTopUpAsync(Guid id, Guid buyerId, CancellationToken ct) =>
        CreateTopUpAsync(id, buyerId, ct, null);

    public Task<Result<CreateTopUpRequestResponse>> CreateTopUpAsync(Guid id, Guid buyerId, CancellationToken ct, Guid? reservationId) =>
        CreateTopUpAsync(id, buyerId, ct, reservationId, null);

    public Task<Result<CreateTopUpRequestResponse>> CreateTopUpAsync(
        Guid id, Guid buyerId, CancellationToken ct, Guid? reservationId, decimal? expectedTotalInNoor) => Run(async (sp, db) =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBuyer(db, buyerId, ct);
        await Lock(db, id, ct);

        var cart = await db.Set<Cart>().SingleAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
        if (cart.Status is not (CartStatus.Ready or CartStatus.AwaitingTopUp))
        {
            return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (!cart.MatchesPaymentQuote(reservationId, expectedTotalInNoor))
        {
            return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.StaleQuote, CartErrorCodes.StaleQuote);
        }

        TopUpRequest? topUp;

        if (cart.TopUpRequestId is Guid topUpId)
        {
            topUp = await db.Set<TopUpRequest>().FindAsync([new TopUpRequestId(topUpId)], ct);
            if (topUp?.CheckoutBatchId is not null)
            {
                return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            if (topUp?.Status is TopUpStatus.UnderReview or TopUpStatus.Rejected or TopUpStatus.Unresolved or TopUpStatus.ManuallyRefunded)
            {
                if (cart.ExpiresAtUtc <= DateTime.UtcNow)
                {
                    return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
                }

                var wallet = await sp.GetRequiredService<IWalletRepository>().GetByUserIdAsync(new UserId(buyerId), cart.ScopeId, ct);
                var amount = decimal.Ceiling(cart.Total - (wallet?.TotalBalance ?? 0m));
                if (amount <= 0)
                {
                    return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
                }

                var rate = await sp.GetRequiredService<ISystemSettingRepository>().GetRialToNoorConversionRateAsync(ct);
                if (rate <= 0 || decimal.Truncate(rate) != rate)
                {
                    return Result<CreateTopUpRequestResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
                }

                topUp = TopUpRequest.CreateGateway(new UserId(buyerId), amount, rate, cart.ScopeId);
                topUp.AttachToCart(cart.Id);
                db.Add(topUp);
                cart.AwaitTopUp(topUp.Id.Value);

                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
        }
        else
        {
            if (cart.Status != CartStatus.Ready || cart.ExpiresAtUtc <= DateTime.UtcNow)
            {
                return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            var wallet = await sp.GetRequiredService<IWalletRepository>().GetByUserIdAsync(new UserId(buyerId), cart.ScopeId, ct);
            var amount = decimal.Ceiling(cart.Total - (wallet?.TotalBalance ?? 0m));
            if (amount <= 0)
            {
                return Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            var rate = await sp.GetRequiredService<ISystemSettingRepository>().GetRialToNoorConversionRateAsync(ct);
            if (rate <= 0 || decimal.Truncate(rate) != rate)
            {
                return Result<CreateTopUpRequestResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
            }

            topUp = TopUpRequest.CreateGateway(new UserId(buyerId), amount, rate, cart.ScopeId);
            topUp.AttachToCart(cart.Id);
            db.Add(topUp);
            cart.AwaitTopUp(topUp.Id.Value);

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        return topUp is not null && topUp.Status == TopUpStatus.Pending
            ? Result<CreateTopUpRequestResponse>.Success(new(topUp.Id.Value, topUp.ClientReferenceCode, topUp.AmountRial!.Value))
            : Result<CreateTopUpRequestResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
    });

    public Task FailAsync(Guid id, Guid buyerId, bool expired, Guid reservationId, CancellationToken ct) =>
        Mutate(id, buyerId, (cart, _) =>
        {
            if (cart.ReservationId == reservationId)
            {
                cart.Fail(expired);
            }
        }, ct);

    public Task FailPreparingAsync(Guid id, Guid buyerId, Guid reservationId, CancellationToken ct) =>
        Mutate(id, buyerId, (cart, _) =>
        {
            if (cart.ReservationId == reservationId && cart.Status == CartStatus.Preparing)
            {
                cart.Fail();
            }
        }, ct);

    public Task RecordSynchronizationAsync(Guid id, Guid buyerId, bool succeeded, string? errorCode, Guid reservationId, CancellationToken ct) =>
        Mutate(id, buyerId, (cart, db) =>
        {
            if (cart.ReservationId != reservationId)
            {
                return;
            }

            cart.RecordSynchronization(succeeded, errorCode);
            if (!succeeded || cart.Status != CartStatus.Paid)
            {
                return;
            }

            foreach (var purchase in db.Set<CoursePurchase>().Where(x => x.CartId == id).ToList())
            {
                if (purchase.Status != CoursePurchaseStatus.NotificationSent)
                {
                    purchase.MarkNotificationSent();
                }
            }
        }, ct);

    private Task Mutate(Guid id, Guid buyerId, Action<Cart, ApplicationDbContext> mutate, CancellationToken ct) => Run(async (_, db) =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockBuyer(db, buyerId, ct);
        await Lock(db, id, ct);

        var cart = await db.Set<Cart>().SingleAsync(x => x.Id == id && x.BuyerId == new UserId(buyerId), ct);
        mutate(cart, db);

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    });

    public Task<IReadOnlyList<Cart>> GetPendingAsync(CancellationToken ct) => Run<IReadOnlyList<Cart>>(async (_, db) =>
    {
        var now = DateTime.UtcNow;
        var query =
            from c in db.Set<Cart>()
            join t in db.Set<TopUpRequest>()
                on EF.Property<Guid?>(c, nameof(Cart.TopUpRequestId))
                equals (Guid?)EF.Property<Guid>(t, nameof(TopUpRequest.Id)) into topUpGroup
            from t in topUpGroup.DefaultIfEmpty()
            where c.CheckoutBatchId == null && !c.Synchronized && (
                c.Status == CartStatus.Paid ||
                c.Status == CartStatus.Failed ||
                c.Status == CartStatus.Expired ||
                ((c.Status == CartStatus.Preparing || c.Status == CartStatus.Ready) && c.ExpiresAtUtc <= now) ||
                  (c.Status == CartStatus.Preparing && c.FactsSelection != null) ||
                (c.Status == CartStatus.AwaitingTopUp && t != null && t.Status != TopUpStatus.Pending))
            orderby c.UpdatedAtUtc
            select c;

        return await query.Take(100).AsNoTracking().ToListAsync(ct);
    });

    private sealed class BuyerPrepareLockLease(IServiceScope scope, IDbContextTransaction tx) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await tx.DisposeAsync();
            scope.Dispose();
        }
    }
}

