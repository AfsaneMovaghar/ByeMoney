using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Carts.Interfaces;

public sealed record CheckoutReplacementState(
    Result? Failure,
    Cart? CartToRelease = null,
    CheckoutBatch? BatchToRelease = null,
    Guid? BlockingBatchId = null);

public interface ICheckoutReplacementStore
{
    Task<CheckoutReplacementState> DecideAsync(
        Guid buyerId,
        string scopeId,
        string requestedType,
        Guid requestedId,
        CheckoutReplaceTarget? replaceTarget,
        CancellationToken ct);

    Task<CheckoutReplacementState> DecideSameCartReopenAsync(
        Guid buyerId,
        string scopeId,
        Guid cartId,
        Guid? expectedReservationId,
        CancellationToken ct);
}
