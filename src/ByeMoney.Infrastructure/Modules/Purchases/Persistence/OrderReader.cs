using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using System.Data;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class OrderReader(ApplicationDbContext db) : IOrderReader
{
    public Task<OrderSnapshot> ReadAsync(
        Guid? buyerId, string? buyerExternalUserId, string scopeId, CancellationToken ct) =>
        ReadAsync(buyerId, buyerExternalUserId, scopeId, search: null, ct);

    public async Task<OrderSnapshot> ReadAsync(
        Guid? buyerId,
        string? buyerExternalUserId,
        string scopeId,
        ClassifiedOrderSearch? search,
        CancellationToken ct)
    {
        // تصویر ثابت مانع مشاهدهٔ نیمهٔ قبل و بعد از commit هم‌زمان خرید می‌شود.
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var users = db.Set<User>().AsNoTracking();
        if (buyerId.HasValue)
        {
            var id = new UserId(buyerId.Value);
            users = users.Where(user => user.Id == id);
        }
        if (buyerExternalUserId is not null)
        {
            users = users.Where(user => user.ExternalUserId == buyerExternalUserId);
        }

        var paymentTerm = search?.PaymentTerm;
        var clientTerm = paymentTerm?.ToUpperInvariant();
        var referenceOwners = db.Set<TopUpRequest>().AsNoTracking()
            .Where(t => paymentTerm != null && t.ScopeId == scopeId &&
                t.PaymentMethod == PaymentMethod.Gateway &&
                (t.ClientReferenceCode == clientTerm ||
                 t.ExternalTransactionId == paymentTerm || t.BankReferenceNumber == paymentTerm))
            .Select(t => t.UserId);

        if (search?.Kind == OrderSearchKind.Phone && search.PhoneVariants.Count > 0)
        {
            var v0 = search.PhoneVariants[0];
            var v1 = search.PhoneVariants.Count > 1 ? search.PhoneVariants[1] : v0;
            var v2 = search.PhoneVariants.Count > 2 ? search.PhoneVariants[2] : v0;
            var v3 = search.PhoneVariants.Count > 3 ? search.PhoneVariants[3] : v0;
            users = users.Where(user =>
                referenceOwners.Contains(user.Id) || (user.Phone != null &&
                (user.Phone.Contains(v0) || user.Phone.Contains(v1) || user.Phone.Contains(v2) || user.Phone.Contains(v3))));
        }
        else if (search?.Kind == OrderSearchKind.BuyerName && !string.IsNullOrEmpty(search.NormalizedTerm))
        {
            var lowerTerm = search.NormalizedTerm.ToLowerInvariant();
            users = users.Where(user =>
                referenceOwners.Contains(user.Id) || ((user.FirstName ?? "") + " " + (user.LastName ?? ""))
                    .Replace("ي", "ی")
                    .Replace("ك", "ک")
                    .ToLower()
                    .Contains(lowerTerm));
        }

        var buyers = await users.Select(user => new OrderBuyer(
            user.Id.Value, user.ExternalUserId, (user.FirstName + " " + user.LastName).Trim(), user.Phone)).ToListAsync(ct);
        var userIds = users.Select(user => user.Id);
        var cartOwners = buyers.Select(buyer => new UserId(buyer.Id)).ToArray();

        if (cartOwners.Length == 0)
        {
            await transaction.CommitAsync(ct);
            return new OrderSnapshot(
                [], [], [], buyers, [], [], [], new HashSet<string>(StringComparer.Ordinal));
        }

        var exactGuid = search?.Kind == OrderSearchKind.OrderId ? search.ExactOrderGuid : null;

        var cartsQuery = db.Set<Cart>().AsNoTracking()
            .Where(cart => cartOwners.Contains(cart.BuyerId) && cart.ScopeId == scopeId);
        var topUpsQuery = db.Set<TopUpRequest>().AsNoTracking()
            .Where(topUp => userIds.Contains(topUp.UserId) && topUp.ScopeId == scopeId);
        var purchasesQuery = db.Set<CoursePurchase>().AsNoTracking()
            .Where(purchase => userIds.Contains(purchase.BuyerId) && purchase.ScopeId == scopeId);
        var physicalPurchasesQuery = db.Set<PhysicalProductPurchase>().AsNoTracking()
            .Where(purchase => userIds.Contains(purchase.BuyerId) && purchase.ScopeId == scopeId);

        if (exactGuid.HasValue && (paymentTerm is null || !await referenceOwners.AnyAsync(ct)))
        {
            var g = exactGuid.Value;
            var topUpId = new TopUpRequestId(g);
            var coursePurchaseId = new CoursePurchaseId(g);
            var physicalPurchaseId = new PhysicalProductPurchaseId(g);
            cartsQuery = cartsQuery.Where(cart => cart.Id == g);
            topUpsQuery = topUpsQuery.Where(topUp => topUp.Id == topUpId || topUp.CartId == g);
            purchasesQuery = purchasesQuery.Where(purchase => purchase.Id == coursePurchaseId || purchase.CartId == g);
            physicalPurchasesQuery = physicalPurchasesQuery.Where(purchase => purchase.Id == physicalPurchaseId || purchase.CartId == g);
        }

        var carts = await cartsQuery.AsSplitQuery().ToListAsync(ct);
        var batchIds = carts.Where(cart => cart.CheckoutBatchId.HasValue)
            .Select(cart => cart.CheckoutBatchId!.Value).Distinct().ToArray();
        var paidCheckoutBatches = batchIds.Length == 0
            ? new Dictionary<Guid, OrderCheckoutBatch>()
            : await db.Set<CheckoutBatch>().AsNoTracking()
                .Where(batch => batchIds.Contains(batch.Id) && batch.ScopeId == scopeId &&
                    cartOwners.Contains(batch.BuyerId) && batch.Status == CheckoutBatchStatus.Paid &&
                    batch.Totals != null)
                .Select(batch => new OrderCheckoutBatch(batch.Id, batch.Groups.Count, batch.Totals!.PriceInNoor))
                .ToDictionaryAsync(batch => batch.Id, ct);
        var topUps = await topUpsQuery.ToListAsync(ct);
        var purchases = await purchasesQuery.ToListAsync(ct);
        var physicalPurchases = await physicalPurchasesQuery.ToListAsync(ct);
        var physicalPurchaseIds = physicalPurchasesQuery.Select(purchase => purchase.Id);
        var cancellations = await db.Set<PhysicalProductCancellation>().AsNoTracking()
            .Where(cancellation => physicalPurchaseIds.Contains(cancellation.PurchaseId)).ToListAsync(ct);
        var closedParcelRefunds = await db.Set<ClosedParcelRefund>().AsNoTracking()
            .Where(refund => physicalPurchaseIds.Contains(refund.PurchaseId)).ToListAsync(ct);
        var settledOrderIds = await db.Set<OrderSettlementItem>().AsNoTracking()
            .Join(
                db.Set<OrderSettlementPeriod>().AsNoTracking().Where(period => period.ScopeId == scopeId),
                item => item.PeriodId,
                period => period.Id,
                (item, _) => item.OrderId)
            .ToListAsync(ct);
        await transaction.CommitAsync(ct);
        return new OrderSnapshot(
            carts, topUps, purchases, buyers, physicalPurchases, cancellations,
            closedParcelRefunds, settledOrderIds.ToHashSet(StringComparer.Ordinal), paidCheckoutBatches);
    }

    public async Task<IReadOnlyList<OrderPurchaseLedgerDebit>> ReadPurchaseLedgerDebitsAsync(
        string scopeId,
        Guid buyerId,
        IReadOnlyCollection<string> referenceIds,
        CancellationToken ct)
    {
        if (referenceIds.Count == 0)
        {
            return [];
        }

        var userId = new UserId(buyerId);
        var refs = referenceIds.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return await db.Set<LedgerEntry>().AsNoTracking()
            .Join(
                db.Set<Account>().AsNoTracking()
                    .Where(account =>
                        account.Type == AccountType.User &&
                        account.UserId == userId &&
                        account.ScopeId == scopeId),
                entry => entry.AccountId,
                account => account.Id,
                (entry, _) => entry)
            .Where(entry =>
                entry.ReferenceType == LedgerReferenceType.Purchase &&
                entry.Amount < 0 &&
                entry.ReferenceId != null &&
                refs.Contains(entry.ReferenceId))
            .Select(entry => new OrderPurchaseLedgerDebit(
                entry.ReferenceId!,
                entry.BalanceType,
                -entry.Amount))
            .ToListAsync(ct);
    }
}
