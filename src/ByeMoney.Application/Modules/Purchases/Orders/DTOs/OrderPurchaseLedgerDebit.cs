using ByeMoney.Domain.Modules.Wallet.Ledgers;

namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

/// <summary>
/// خلاصهٔ خواندنی یک ردیف بدهکار خرید در دفتر کل (مبلغ مثبت‌شده به نور).
/// </summary>
public sealed record OrderPurchaseLedgerDebit(
    string ReferenceId,
    LedgerBalanceType BalanceType,
    decimal AmountInNoor);
