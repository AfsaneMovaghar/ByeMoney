using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;

namespace ByeMoney.Application.Modules.Wallet.Transactions.DTOs;

/// <summary>
/// ردیف خام تجمیع‌شدهٔ دفتر کل برای پنل مدیریت پیش از نگاشت به DTO نهایی.
/// </summary>
public sealed record AdminLedgerTransactionRow(
    Guid TransactionId,
    string UserExternalId,
    string? FirstName,
    string? LastName,
    LedgerReferenceType ReferenceType,
    string? ReferenceId,
    decimal AmountNoor,
    decimal GiftAmountNoor,
    DateTime CreatedAtUtc,
    Guid? OrderCartId,
    PaymentMethod? PaymentMethod = null);
