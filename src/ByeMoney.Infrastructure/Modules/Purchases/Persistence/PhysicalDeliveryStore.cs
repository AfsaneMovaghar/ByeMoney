using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class PhysicalDeliveryStore(
    ApplicationDbContext db,
    ILogger<PhysicalDeliveryStore>? logger = null) : IPhysicalDeliveryStore
{
    public Task<PhysicalPurchaseOwner?> FindOwnerAsync(Guid purchaseId, CancellationToken ct) =>
        db.Set<PhysicalProductPurchase>()
            .AsNoTracking()
            .Where(x => x.Id == new PhysicalProductPurchaseId(purchaseId) &&
                !db.Set<Cart>().Any(c => c.Id == x.CartId && c.CheckoutBatchId != null && !c.Synchronized))
            .Select(x => new PhysicalPurchaseOwner(x.BuyerId.Value, x.CartId))
            .SingleOrDefaultAsync(ct);

    public Task<PhysicalPurchaseOwner?> FindCartOwnerAsync(Guid cartId, CancellationToken ct) =>
        db.Set<Cart>()
            .AsNoTracking()
            .Where(x => x.Id == cartId && (x.CheckoutBatchId == null || x.Synchronized))
            .Select(x => new PhysicalPurchaseOwner(x.BuyerId.Value, x.Id))
            .SingleOrDefaultAsync(ct);

    public async Task<IReadOnlyList<PhysicalProductPurchase>> GetPurchasesAsync(Guid cartId, CancellationToken ct) =>
        await db.Set<PhysicalProductPurchase>()
            .Where(x => x.CartId == cartId)
            .OrderBy(x => x.Id)
            .ToListAsync(ct);

    public Task<Cart?> GetCartForUpdateAsync(Guid cartId, CancellationToken ct) =>
        db.Set<Cart>().SingleOrDefaultAsync(x => x.Id == cartId, ct);

    public Task<bool> HasSettledOrderAsync(Guid cartId, IReadOnlyCollection<Guid> purchaseIds, CancellationToken ct)
    {
        var orderIds = purchaseIds.Select(id => OrderIdFormat.For(OrderSourceType.Purchase, id))
            .Append(OrderIdFormat.For(OrderSourceType.Cart, cartId)).ToArray();
        return db.Set<OrderSettlementItem>().AnyAsync(x => orderIds.Contains(x.OrderId), ct);
    }

    public async Task<ShippingAddress?> GetCartShippingAddressAsync(Guid cartId, CancellationToken ct)
    {
        var cart = await db.Set<Cart>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == cartId, ct);
        return cart?.ShippingAddress;
    }

    public async Task<string?> GetCartShippingOriginIdAsync(Guid cartId, CancellationToken ct)
    {
        var cart = await db.Set<Cart>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == cartId, ct);
        return cart?.ShippingOriginId;
    }

    public async Task<int?> GetCartShippingOriginCityIdAsync(Guid cartId, CancellationToken ct)
    {
        var cart = await db.Set<Cart>()
            .AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == cartId, ct);
        return cart?.ShippingOriginCityId;
    }

    public Task<bool> GetCartRequestPostexPackagingAsync(Guid cartId, CancellationToken ct) =>
        db.Set<Cart>()
            .AsNoTracking()
            .Where(x => x.Id == cartId && (x.CheckoutBatchId == null || x.Synchronized))
            .Select(x => x.RequestPostexPackaging)
            .SingleOrDefaultAsync(ct);

    public Task<CartShippingSnapshot?> GetCartShippingSnapshotAsync(Guid cartId, CancellationToken ct) =>
        db.Set<Cart>()
            .AsNoTracking()
            .Where(x => x.Id == cartId && (x.CheckoutBatchId == null || x.Synchronized))
            .Select(x => x.ShippingSnapshot)
            .SingleOrDefaultAsync(ct);

    public async Task<Guid?> GetCartShippingRegionIdAsync(Guid cartId, CancellationToken ct)
    {
        var snapshot = await GetCartShippingSnapshotAsync(cartId, ct);
        return snapshot?.RegionId;
    }

    public async Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetShippedAsync(
        DateTime shippedAtOrBeforeUtc,
        IReadOnlyCollection<string> providers,
        int limit,
        bool excludeOpenCarrierAlerts,
        CancellationToken ct)
    {
        var providerKeys = providers.ToArray();
        var query = db.Set<PhysicalProductPurchase>()
            .AsNoTracking()
            .Where(x => x.DeliveryStatus == PhysicalDeliveryStatus.Shipped &&
                x.CarrierReturnedAtUtc == null &&
                x.ShippedAtUtc != null && x.ShippedAtUtc <= shippedAtOrBeforeUtc);

        if (excludeOpenCarrierAlerts)
        {
            // هشدار حل‌نشده و بسته‌شده بدون تسویه تحویل خودکار نمی‌شوند؛ همگام‌سازی همچنان آن‌ها را می‌خواند.
            query = query.Where(x =>
                x.ClosedParcelRefundedAtUtc == null &&
                (x.CarrierAlertCode == null ||
                 x.CarrierAlertResolution == CarrierReturnResolution.DeliveryConfirmed));
        }

        if (providerKeys.Length > 0)
        {
            query = query.Where(x => x.TrackingProvider != null && providerKeys.Contains(x.TrackingProvider));
        }

        return await query
            .OrderBy(x => x.ShippedAtUtc)
            .Take(limit)
            .Select(x => new PhysicalDeliveryCandidate(
                x.Id.Value, x.BuyerId.Value, x.CartId,
                x.TrackingCode, x.TrackingProvider, x.ProviderParcelId, x.ShippedAtUtc, x.TrackingUrl))
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetPreparingWithCarrierReferenceAsync(
        IReadOnlyCollection<string> providers, int limit, CancellationToken ct)
    {
        var providerKeys = providers.ToArray();
        return await db.Set<PhysicalProductPurchase>()
            .AsNoTracking()
            .Where(x => x.DeliveryStatus == PhysicalDeliveryStatus.Preparing &&
                x.ProviderParcelId != null &&
                x.TrackingProvider != null &&
                x.CancelledQuantity < x.Quantity &&
                providerKeys.Contains(x.TrackingProvider))
            .OrderBy(x => x.CarrierPaymentPendingSinceUtc.HasValue)
            .ThenBy(x => x.CreatedAtUtc)
            .Take(limit)
            .Select(x => new PhysicalDeliveryCandidate(
                x.Id.Value, x.BuyerId.Value, x.CartId,
                x.TrackingCode, x.TrackingProvider, x.ProviderParcelId, x.ShippedAtUtc, x.TrackingUrl))
            .ToListAsync(ct);
    }

    public async Task<bool> IsProviderParcelAssignedToAnotherCartAsync(
        string provider, string providerParcelId, Guid cartId, CancellationToken ct)
    {
        var active = db.Set<PhysicalProductPurchase>().AsNoTracking()
            .Where(x => x.CartId != cartId && x.TrackingProvider == provider &&
                x.ProviderParcelId == providerParcelId);
        if (provider != PhysicalProductPurchase.PostexProvider)
        {
            return await active.AnyAsync(ct);
        }

        return await db.Set<Cart>().AsNoTracking().AnyAsync(x => x.Id != cartId &&
            (x.CancelledPostexParcelId == providerParcelId || active.Any(p => p.CartId == x.Id)), ct);
    }

    public async Task<T> ExecuteLockedAsync<T>(Guid buyerId, Guid cartId, Func<Task<T>> work, CancellationToken ct)
    {
        // ترتیب قفل‌ها (خریدار، سپس سبد) همان ترتیب لغو است؛ استثنای کار بدون commit تراکنش را برمی‌گرداند.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PurchaseAdvisoryLocks.LockBuyerAsync(db, buyerId, ct);
        await PurchaseAdvisoryLocks.LockCartAsync(db, cartId, ct);

        // داده‌ای که قبل از قفل (یا دور قبلی همگام‌سازی) خوانده شده ممکن است بعد از اصلاح مرسوله قدیمی باشد.
        foreach (var entry in db.ChangeTracker.Entries<PhysicalProductPurchase>()
                     .Where(x => x.State == EntityState.Unchanged && x.Entity.CartId == cartId).ToArray())
        {
            await entry.ReloadAsync(ct);
        }

        foreach (var entry in db.ChangeTracker.Entries<Cart>()
                     .Where(x => x.State == EntityState.Unchanged && x.Entity.Id == cartId).ToArray())
        {
            await entry.ReloadAsync(ct);
        }

        var result = await work();
        await tx.CommitAsync(ct);
        return result;
    }

    public async Task RecordActualCarrierCostAsync(
        Guid cartId, decimal? actualCostIrr, string? currency, DateTime recordedAtUtc, CancellationToken ct)
    {
        if (actualCostIrr is null or < 0 || string.IsNullOrWhiteSpace(currency))
        {
            return;
        }

        var cart = await db.Set<Cart>().SingleOrDefaultAsync(x => x.Id == cartId, ct);
        if (cart is null)
        {
            return;
        }

        var update = cart.RecordActualCarrierCost(actualCostIrr.Value, currency, recordedAtUtc);
        if (!update.Changed)
        {
            return;
        }

        if (update.OverwroteDifferentValue)
        {
            logger?.LogWarning(
                "Actual carrier cost changed for Cart {CartId}: {PreviousCostIrr} {PreviousCurrency} -> {NewCostIrr} {NewCurrency}",
                cartId,
                update.PreviousCostIrr,
                update.PreviousCurrency,
                cart.ActualCarrierCostIrr,
                cart.ActualCarrierCostCurrency);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task RecordLastEditedByAdminAsync(
        Guid cartId, Guid adminUserId, DateTime editedAtUtc, CancellationToken ct)
    {
        var cart = await db.Set<Cart>().SingleOrDefaultAsync(x => x.Id == cartId, ct);
        if (cart is null)
        {
            return;
        }

        cart.MarkLastEditedByAdmin(adminUserId, editedAtUtc);
        await db.SaveChangesAsync(ct);
    }
}
