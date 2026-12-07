using ByeMoney.Domain.Modules.Wallet.Ledgers;

namespace ByeMoney.Application.Modules.Wallet.Transactions.DTOs;

public sealed record AdminLedgerTransactionReadFilter(
    int Page,
    int PageSize,
    string? UserExternalId,
    LedgerReferenceType? Type,
    LedgerTransactionDirection? Direction,
    DateTime? FromUtc,
    DateTime? ToUtc);
