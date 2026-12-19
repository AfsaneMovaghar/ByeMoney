using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;

namespace ByeMoney.Application.Modules.Purchases.Carts.Interfaces;

public sealed record CheckoutBatchRead(CheckoutBatch Batch, TopUpRequest? TopUp, IReadOnlyList<Cart> Orders);

public interface ICheckoutBatchStore
{
    Task<Result<CheckoutBatch>> CreateAsync(CheckoutBatch batch, CancellationToken ct);
    Task<CheckoutBatchRead?> FindAsync(Guid id, Guid buyerId, string scopeId, CancellationToken ct);
    Task<CheckoutBatchRead?> FindByTopUpAsync(Guid topUpId, Guid buyerId, string scopeId, CancellationToken ct);
    Task<CheckoutBatchRead?> FindActiveAsync(Guid buyerId, string scopeId, CancellationToken ct);
    Task<IReadOnlyList<CheckoutBatchRead>> GetPendingAsync(CancellationToken ct);
}
