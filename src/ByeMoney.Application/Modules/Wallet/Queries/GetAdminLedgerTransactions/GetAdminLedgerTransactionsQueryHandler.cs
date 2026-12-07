using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using ByeMoney.Application.Modules.Wallet.Transactions.Interfaces;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using MediatR;

namespace ByeMoney.Application.Modules.Wallet.Queries.GetAdminLedgerTransactions;

public sealed class GetAdminLedgerTransactionsQueryHandler(IAdminLedgerTransactionReader reader)
    : IRequestHandler<GetAdminLedgerTransactionsQuery, WalletTransactionPage<AdminLedgerTransactionItem>>
{
    public async Task<WalletTransactionPage<AdminLedgerTransactionItem>> Handle(
        GetAdminLedgerTransactionsQuery request,
        CancellationToken cancellationToken)
    {
        var filter = request.Filter;

        LedgerReferenceType? parsedType = filter.Type is not null
            ? Enum.Parse<LedgerReferenceType>(filter.Type, ignoreCase: true)
            : null;

        LedgerTransactionDirection? parsedDirection = filter.Direction is not null
            ? Enum.Parse<LedgerTransactionDirection>(filter.Direction, ignoreCase: true)
            : null;

        var readFilter = new AdminLedgerTransactionReadFilter(
            filter.Page,
            filter.PageSize,
            filter.UserExternalId?.Trim(),
            parsedType,
            parsedDirection,
            filter.FromUtc?.UtcDateTime,
            filter.ToUtc?.UtcDateTime);

        var page = await reader.ListAsync(readFilter, FinancialScope.TarheElahi, cancellationToken);

        var items = page.Items.Select(ToItem).ToArray();
        return new WalletTransactionPage<AdminLedgerTransactionItem>(items, page.Page, page.PageSize, page.TotalCount);
    }

    private static AdminLedgerTransactionItem ToItem(AdminLedgerTransactionRow row)
    {
        var displayName = $"{row.FirstName} {row.LastName}".Trim();
        var orderId = row.OrderCartId.HasValue
            ? OrderIdFormat.For(OrderSourceType.Cart, row.OrderCartId.Value)
            : null;

        Guid? topUpId = row.ReferenceType == LedgerReferenceType.TopUp &&
                        Guid.TryParse(row.ReferenceId, out var parsedTopUpId)
            ? parsedTopUpId
            : null;

        var paymentMethod = topUpId.HasValue
            ? row.PaymentMethod?.ToString()
            : null;

        return new AdminLedgerTransactionItem(
            row.TransactionId,
            row.UserExternalId,
            string.IsNullOrWhiteSpace(displayName) ? null : displayName,
            row.ReferenceType.ToString(),
            row.AmountNoor,
            row.GiftAmountNoor,
            row.CreatedAtUtc,
            orderId,
            topUpId,
            paymentMethod);
    }
}
