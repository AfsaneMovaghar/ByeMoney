namespace ByeMoney.Application.Modules.Wallet.Transactions.DTOs;

/// <summary>
/// ردیف گردش دفتر کل برای پنل مدیریت؛ ردیف‌های عادی و هدیهٔ یک تراکنش جمع شده‌اند.
/// </summary>
public sealed record AdminLedgerTransactionItem(
    Guid TransactionId,
    string UserExternalId,
    string? UserDisplayName,
    string Type,
    decimal AmountNoor,
    decimal GiftAmountNoor,
    DateTime CreatedAtUtc,
    string? OrderId,
    Guid? TopUpId,
    string? PaymentMethod = null);
