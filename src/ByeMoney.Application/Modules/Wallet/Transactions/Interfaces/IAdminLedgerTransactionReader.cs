using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;

namespace ByeMoney.Application.Modules.Wallet.Transactions.Interfaces;

public interface IAdminLedgerTransactionReader
{
    /// <summary>
    /// گردش دفتر کل کاربران در scope مشخص‌شده، جدیدترین اول.
    /// </summary>
    Task<WalletTransactionPage<AdminLedgerTransactionRow>> ListAsync(
        AdminLedgerTransactionReadFilter filter, string scopeId, CancellationToken ct);
}
