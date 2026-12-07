using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using MediatR;

namespace ByeMoney.Application.Modules.Wallet.Queries.GetAdminLedgerTransactions;

public sealed record GetAdminLedgerTransactionsQuery(AdminLedgerTransactionsFilter Filter)
    : IRequest<WalletTransactionPage<AdminLedgerTransactionItem>>;
