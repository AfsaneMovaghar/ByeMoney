using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Services;

namespace ByeMoney.Application.Modules.Purchases.Orders.Interfaces;

public interface IOrderReader
{
    Task<OrderSnapshot> ReadAsync(Guid? buyerId, string? buyerExternalUserId, string scopeId, CancellationToken ct);

    Task<OrderSnapshot> ReadAsync(
        Guid? buyerId,
        string? buyerExternalUserId,
        string scopeId,
        ClassifiedOrderSearch? search,
        CancellationToken ct) =>
        ReadAsync(buyerId, buyerExternalUserId, scopeId, ct);

    Task<IReadOnlyList<OrderPurchaseLedgerDebit>> ReadPurchaseLedgerDebitsAsync(
        string scopeId,
        Guid buyerId,
        IReadOnlyCollection<string> referenceIds,
        CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<OrderPurchaseLedgerDebit>>([]);
}
