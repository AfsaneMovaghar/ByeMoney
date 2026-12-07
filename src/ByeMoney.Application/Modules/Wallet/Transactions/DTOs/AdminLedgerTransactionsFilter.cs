namespace ByeMoney.Application.Modules.Wallet.Transactions.DTOs;

public sealed record AdminLedgerTransactionsFilter(
    int Page = 1,
    int PageSize = 20,
    string? UserExternalId = null,
    string? Type = null,
    string? Direction = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null);
