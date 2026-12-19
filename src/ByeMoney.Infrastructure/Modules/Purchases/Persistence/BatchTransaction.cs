using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Services;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class BatchTransaction(IServiceScopeFactory scopes) : IBatchTransaction
{
    public Task Run(CheckoutBatch expected, Action<CheckoutBatch> change, CancellationToken ct) =>
        Execute(expected, change, null, ct);

    public Task Pay(CheckoutBatch expected, Func<CheckoutBatch, TopUpRequest?, BatchFunds, BatchWrite> change,
        CancellationToken ct) => Execute(expected, null, change, ct);

    private async Task Execute(CheckoutBatch expected, Action<CheckoutBatch>? change,
        Func<CheckoutBatch, TopUpRequest?, BatchFunds, BatchWrite>? settle, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ApplicationDbContext>();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await PurchaseAdvisoryLocks.LockBuyerAsync(db, expected.BuyerId.Value, ct);
        await PurchaseAdvisoryLocks.LockCartAsync(db, expected.Id, ct);
        var b = await db.Set<CheckoutBatch>().Include(x => x.Groups).SingleAsync(x =>
            x.Id == expected.Id && x.BuyerId == expected.BuyerId && x.ScopeId == expected.ScopeId, ct);
        if (b.Version != expected.Version || b.Status != expected.Status || b.QuoteVersion != expected.QuoteVersion)
        {
            return;
        }
        if (settle is null)
        {
            change!(b);
            if (b.Status == CheckoutBatchStatus.Ready && expected.Status == CheckoutBatchStatus.Preparing)
            {
                db.AddRange(b.Groups);
            }
            if (b.SyncStatus == CheckoutBatchSyncStatus.Synced && b.Status == CheckoutBatchStatus.Paid)
            {
                var orders = await db.Set<Cart>().Where(x => x.CheckoutBatchId == b.Id).ToListAsync(ct);
                foreach (var order in orders)
                {
                    order.RecordSynchronization(true, null);
                }
                var ids = orders.Select(x => (Guid?)x.Id).ToArray();
                foreach (var purchase in await db.Set<CoursePurchase>().Where(x => ids.Contains(x.CartId)).ToListAsync(ct))
                {
                    if (purchase.Status != CoursePurchaseStatus.NotificationSent)
                    {
                        purchase.MarkNotificationSent();
                    }
                }
            }
        }
        else
        {
            // LINQ قفل ردیفی ندارد. نتیجهٔ بررسی بانکی تا پایان ثبت خرید نباید تغییر کند.
            var top = await db.Set<TopUpRequest>()
                .FromSqlInterpolated($"SELECT * FROM \"TopUpRequests\" WHERE \"CheckoutBatchId\" = {b.Id} FOR UPDATE")
                .SingleOrDefaultAsync(ct);
            var funds = await LoadFunds(sp, db, b, ct);
            var write = settle(b, top, funds);
            if (write.Charge is not null)
            {
                db.Add(write.Charge);
            }
            foreach (var payment in write.Payments ?? [])
            {
                db.Add(payment.Order!);
                db.AddRange(payment.Purchases);
                db.AddRange(payment.PhysicalPurchases);
                db.AddRange(payment.LedgerEntries);
            }
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    private static async Task<BatchFunds> LoadFunds(IServiceProvider sp, ApplicationDbContext db, CheckoutBatch b,
        CancellationToken ct)
    {
        var digital = b.Groups.SelectMany(g => g.Items).Where(i => i.Type != ProductItemType.Product).ToArray();
        var ids = digital.Select(i => i.ExternalItemId).ToArray();
        var parents = digital.Where(i => i.Type == ProductItemType.CourseChapter).Select(i => i.ParentExternalId).ToArray();
        var eligible = await db.Set<User>().AnyAsync(u => u.Id == b.BuyerId && u.IsActive &&
            u.ExternalUserId == b.BuyerExternalUserId, ct) &&
            !parents.Intersect(ids).Any() && (ids.Length == 0 || !await db.Set<CoursePurchase>().AnyAsync(p =>
                p.BuyerId == b.BuyerId && (ids.Contains(p.Snapshot.ExternalProductId) ||
                p.Snapshot.ItemType == ProductItemType.Course && parents.Contains(p.Snapshot.ExternalProductId)), ct));
        var provisioning = sp.GetRequiredService<IUserWalletProvisioningService>();
        await sp.GetRequiredService<IWalletRepository>().GetByUserIdForUpdateAsync(b.BuyerId, b.ScopeId, ct);
        var wallet = await provisioning.GetOrCreateUserWalletAsync(b.BuyerId, b.ScopeId, ct);
        var system = b.Totals!.PriceInNoor > 0 ? await provisioning.GetOrCreateSystemAccountAsync(b.ScopeId, ct) : null;
        var rate = await PurchaseReferenceRateReader.ReadAsync(sp.GetRequiredService<ISystemSettingRepository>(), ct);
        return new(wallet, system, rate ?? throw new InvalidOperationException(), eligible);
    }
}

