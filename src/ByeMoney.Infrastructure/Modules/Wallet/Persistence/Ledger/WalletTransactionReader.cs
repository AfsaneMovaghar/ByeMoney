using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using ByeMoney.Application.Modules.Wallet.Transactions.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using WalletEntity = ByeMoney.Domain.Modules.Wallet.Wallets.Wallet;

namespace ByeMoney.Infrastructure.Modules.Wallet.Persistence.Ledger;

/// <summary>
/// خواندن گردش کیف پول و دفتر کل از Ledger. ردیف‌های عادی و هدیهٔ یک تراکنش (TransactionId)
/// روی یک حساب در یک ردیف جمع می‌شوند و فقط حساب‌های کیف پول همان scope خوانده می‌شوند.
/// </summary>
public sealed class WalletTransactionReader(ApplicationDbContext db)
    : IWalletTransactionReader, IAdminLedgerTransactionReader
{
    public async Task<WalletTransactionPage<WalletTransactionRow>> ListAsync(
        UserId userId, string scopeId, int page, int pageSize, CancellationToken ct)
    {
        var wallet = await db.Set<WalletEntity>()
            .AsNoTracking()
            .FirstOrDefaultAsync(w => w.UserId == userId && w.ScopeId == scopeId, ct);

        if (wallet is null)
        {
            return new WalletTransactionPage<WalletTransactionRow>([], page, pageSize, 0);
        }

        var accountEntries = db.Set<LedgerEntry>()
            .AsNoTracking()
            .Where(entry => entry.AccountId == wallet.AccountId);

        var transactions = AggregateTransactions(accountEntries);
        var totalCount = await transactions.CountAsync(ct);

        var pageRows = await transactions
            .OrderByDescending(row => row.CreatedAtUtc)
            .ThenByDescending(row => row.TransactionId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        if (pageRows.Count == 0)
        {
            return new WalletTransactionPage<WalletTransactionRow>([], page, pageSize, totalCount);
        }

        var metadata = await LoadMetadataAsync(accountEntries, pageRows, ct);

        var topUpIds = pageRows.Where(row => row.ReferenceType == LedgerReferenceType.TopUp)
            .Select(row => metadata.ReferenceIds.GetValueOrDefault((row.TransactionId, row.AccountId)))
            .Where(id => Guid.TryParse(id, out _)).Select(id => new TopUpRequestId(Guid.Parse(id!))).Distinct().ToArray();
        var references = await db.Set<TopUpRequest>().AsNoTracking()
            .Where(t => topUpIds.Contains(t.Id) && t.UserId == userId && t.ScopeId == scopeId &&
                t.PaymentMethod == PaymentMethod.Gateway)
            .Select(t => new { t.Id, t.ClientReferenceCode })
            .ToDictionaryAsync(t => t.Id, t => t.ClientReferenceCode, ct);
        var items = pageRows
            .Select(row => new WalletTransactionRow(
                row.TransactionId,
                row.ReferenceType,
                metadata.ReferenceIds.GetValueOrDefault((row.TransactionId, row.AccountId)),
                row.AmountNoor,
                row.GiftAmountNoor,
                row.CreatedAtUtc,
                metadata.OrderCartIds.TryGetValue(row.TransactionId, out var cartId) ? cartId : null,
                metadata.PaymentMethodsByTransaction.TryGetValue(row.TransactionId, out var method) ? method : null,
                row.ReferenceType == LedgerReferenceType.TopUp && Guid.TryParse(metadata.ReferenceIds.GetValueOrDefault((row.TransactionId, row.AccountId)), out var id)
                    ? references.GetValueOrDefault(new TopUpRequestId(id)) : null))
            .ToArray();

        return new WalletTransactionPage<WalletTransactionRow>(items, page, pageSize, totalCount);
    }

    public async Task<WalletTransactionPage<AdminLedgerTransactionRow>> ListAsync(
        AdminLedgerTransactionReadFilter filter, string scopeId, CancellationToken ct)
    {
        var scopedWallets = from wallet in db.Set<WalletEntity>().AsNoTracking()
                            join user in db.Set<User>().AsNoTracking() on wallet.UserId equals user.Id
                            where wallet.ScopeId == scopeId
                            select new
                            {
                                wallet.AccountId,
                                user.ExternalUserId,
                                user.FirstName,
                                user.LastName
                            };

        if (filter.UserExternalId is not null)
        {
            scopedWallets = scopedWallets.Where(w => w.ExternalUserId == filter.UserExternalId);
        }

        var scopedEntries = from entry in db.Set<LedgerEntry>().AsNoTracking()
                            join wallet in scopedWallets on entry.AccountId equals wallet.AccountId
                            select entry;

        if (filter.Type.HasValue)
        {
            var type = filter.Type.Value;
            scopedEntries = scopedEntries.Where(entry => entry.ReferenceType == type);
        }

        var transactions = AggregateTransactions(scopedEntries);

        if (filter.Direction == LedgerTransactionDirection.Credit)
        {
            transactions = transactions.Where(row => row.AmountNoor > 0m);
        }
        else if (filter.Direction == LedgerTransactionDirection.Debit)
        {
            transactions = transactions.Where(row => row.AmountNoor < 0m);
        }

        if (filter.FromUtc.HasValue)
        {
            var fromUtc = filter.FromUtc.Value;
            transactions = transactions.Where(row => row.CreatedAtUtc >= fromUtc);
        }

        if (filter.ToUtc.HasValue)
        {
            var toUtc = filter.ToUtc.Value;
            transactions = transactions.Where(row => row.CreatedAtUtc < toUtc);
        }

        var totalCount = await transactions.CountAsync(ct);

        var pageRows = await transactions
            .OrderByDescending(row => row.CreatedAtUtc)
            .ThenByDescending(row => row.TransactionId)
            .Skip((filter.Page - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(ct);

        if (pageRows.Count == 0)
        {
            return new WalletTransactionPage<AdminLedgerTransactionRow>([], filter.Page, filter.PageSize, totalCount);
        }

        var accountIds = pageRows.Select(row => row.AccountId).Distinct().ToArray();
        var usersByAccountId = await scopedWallets
            .Where(w => accountIds.Contains(w.AccountId))
            .ToDictionaryAsync(w => w.AccountId, ct);

        var metadata = await LoadMetadataAsync(scopedEntries, pageRows, ct);

        var items = pageRows
            .Select(row =>
            {
                var owner = usersByAccountId[row.AccountId];
                return new AdminLedgerTransactionRow(
                    row.TransactionId,
                    owner.ExternalUserId,
                    owner.FirstName,
                    owner.LastName,
                    row.ReferenceType,
                    metadata.ReferenceIds.GetValueOrDefault((row.TransactionId, row.AccountId)),
                    row.AmountNoor,
                    row.GiftAmountNoor,
                    row.CreatedAtUtc,
                    metadata.OrderCartIds.TryGetValue(row.TransactionId, out var cartId) ? cartId : null,
                    metadata.PaymentMethodsByTransaction.TryGetValue(row.TransactionId, out var method) ? method : null);
            })
            .ToArray();

        return new WalletTransactionPage<AdminLedgerTransactionRow>(items, filter.Page, filter.PageSize, totalCount);
    }

    private static IQueryable<AggregatedTransaction> AggregateTransactions(IQueryable<LedgerEntry> entries) =>
        entries
            .GroupBy(entry => new { entry.TransactionId, entry.AccountId, entry.ReferenceType })
            .Select(group => new AggregatedTransaction
            {
                TransactionId = group.Key.TransactionId,
                AccountId = group.Key.AccountId,
                ReferenceType = group.Key.ReferenceType,
                AmountNoor = group.Sum(entry => entry.Amount),
                GiftAmountNoor = group.Sum(entry => entry.BalanceType == LedgerBalanceType.Gift ? entry.Amount : 0m),
                CreatedAtUtc = group.Min(entry => entry.CreatedAtUtc)
            });

    private async Task<TransactionMetadata> LoadMetadataAsync(
        IQueryable<LedgerEntry> scopedEntries,
        IReadOnlyList<AggregatedTransaction> pageRows,
        CancellationToken ct)
    {
        var transactionIds = pageRows.Select(row => row.TransactionId).Distinct().ToArray();
        var referenceIds = await LoadReferenceIdsAsync(scopedEntries, transactionIds, ct);
        var orderCartIds = await LoadOrderCartIdsAsync(transactionIds, ct);

        var topUpIdsByTransaction = pageRows
            .Where(row => row.ReferenceType == LedgerReferenceType.TopUp)
            .Select(row => new
            {
                row.TransactionId,
                Parsed = Guid.TryParse(
                    referenceIds.GetValueOrDefault((row.TransactionId, row.AccountId)), out var guid)
                    ? new TopUpRequestId(guid)
                    : (TopUpRequestId?)null
            })
            .Where(x => x.Parsed.HasValue)
            .GroupBy(x => x.TransactionId)
            .ToDictionary(x => x.Key, x => x.First().Parsed!.Value);

        var paymentMethods = await LoadTopUpPaymentMethodsAsync(
            topUpIdsByTransaction.Values.Distinct().ToArray(),
            ct);

        var paymentMethodsByTransaction = new Dictionary<Guid, PaymentMethod>();
        foreach (var (txId, topUpId) in topUpIdsByTransaction)
        {
            if (paymentMethods.TryGetValue(topUpId, out var method))
            {
                paymentMethodsByTransaction[txId] = method;
            }
        }

        return new TransactionMetadata(referenceIds, orderCartIds, paymentMethodsByTransaction);
    }

    private static async Task<Dictionary<(Guid TransactionId, AccountId AccountId), string?>> LoadReferenceIdsAsync(
        IQueryable<LedgerEntry> scopedEntries, Guid[] transactionIds, CancellationToken ct)
    {
        var references = await scopedEntries
            .Where(entry => transactionIds.Contains(entry.TransactionId))
            .Select(entry => new { entry.TransactionId, entry.AccountId, entry.ReferenceId })
            .ToListAsync(ct);

        return references
            .GroupBy(reference => (reference.TransactionId, reference.AccountId))
            .ToDictionary(
                group => group.Key,
                group => group
                    .Select(reference => reference.ReferenceId)
                    .Where(referenceId => referenceId is not null)
                    .OrderBy(referenceId => referenceId, StringComparer.Ordinal)
                    .FirstOrDefault());
    }

    /// <summary>
    /// سفارش مرتبط: TransactionId خرید سبد همان شناسهٔ سبد است و TransactionId برگشت لغو فیزیکی همان
    /// OperationId لغو است که سبدش در رکورد لغو ثبت شده است.
    /// </summary>
    private async Task<Dictionary<Guid, Guid>> LoadOrderCartIdsAsync(Guid[] transactionIds, CancellationToken ct)
    {
        var cartIds = await db.Set<Cart>()
            .AsNoTracking()
            .Where(cart => transactionIds.Contains(cart.Id))
            .Select(cart => cart.Id)
            .ToListAsync(ct);

        var cancellations = await db.Set<PhysicalProductCancellation>()
            .AsNoTracking()
            .Where(cancellation => transactionIds.Contains(cancellation.OperationId))
            .Select(cancellation => new { cancellation.OperationId, cancellation.CartId })
            .Distinct()
            .ToListAsync(ct);

        var result = cartIds.ToDictionary(cartId => cartId, cartId => cartId);
        foreach (var cancellation in cancellations)
        {
            result.TryAdd(cancellation.OperationId, cancellation.CartId);
        }

        return result;
    }

    private async Task<Dictionary<TopUpRequestId, PaymentMethod>> LoadTopUpPaymentMethodsAsync(
        TopUpRequestId[] topUpIds, CancellationToken ct)
    {
        if (topUpIds.Length == 0)
        {
            return [];
        }

        return await db.Set<TopUpRequest>()
            .AsNoTracking()
            .Where(topUp => topUpIds.Contains(topUp.Id))
            .Select(topUp => new { topUp.Id, topUp.PaymentMethod })
            .ToDictionaryAsync(topUp => topUp.Id, topUp => topUp.PaymentMethod, ct);
    }

    private sealed class AggregatedTransaction
    {
        public Guid TransactionId { get; init; }
        public AccountId AccountId { get; init; }
        public LedgerReferenceType ReferenceType { get; init; }
        public decimal AmountNoor { get; init; }
        public decimal GiftAmountNoor { get; init; }
        public DateTime CreatedAtUtc { get; init; }
    }

    private sealed record TransactionMetadata(
        Dictionary<(Guid TransactionId, AccountId AccountId), string?> ReferenceIds,
        Dictionary<Guid, Guid> OrderCartIds,
        Dictionary<Guid, PaymentMethod> PaymentMethodsByTransaction);
}
