using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

public sealed class CheckoutBlockingFailure : Result
{
    private CheckoutBlockingFailure(string errorMessage, string errorCode, Guid? blockingBatchId)
        : base(false, errorMessage, ResultStatus.Conflict, errorCode)
    {
        BlockingBatchId = blockingBatchId;
    }

    public Guid? BlockingBatchId { get; }

    public static CheckoutBlockingFailure Conflict(string errorMessage, string errorCode, Guid? blockingBatchId = null) =>
        new(errorMessage, errorCode, blockingBatchId);
}

public sealed class CheckoutReplacementCoordinator(
    ICheckoutReplacementStore replacementStore,
    ICartStore cartStore,
    ICartPricingClient cartPricing,
    IBatchReservations batchReservations,
    IBatchTransaction batchTransaction,
    ILogger<CheckoutReplacementCoordinator> logger)
{
    private const int MaxReleaseSteps = 4;

    public async Task<Result> EnsureCanStartAsync(
        Guid buyerId,
        string scopeId,
        string requestedType,
        Guid requestedId,
        CheckoutReplaceTarget? replaceTarget,
        CancellationToken ct)
    {
        for (var step = 0; step < MaxReleaseSteps; step++)
        {
            var decision = await replacementStore.DecideAsync(
                buyerId,
                scopeId,
                requestedType,
                requestedId,
                replaceTarget,
                ct);
            if (decision.Failure is not null)
            {
                return decision.BlockingBatchId.HasValue
                    ? CheckoutBlockingFailure.Conflict(
                        decision.Failure.ErrorMessage ?? CartErrors.Conflict,
                        decision.Failure.ErrorCode ?? CartErrorCodes.BatchConflict,
                        decision.BlockingBatchId)
                    : decision.Failure;
            }

            if (decision.CartToRelease is { } cart)
            {
                var releaseResult = await ReleaseCartAsync(cart, buyerId, ct);
                if (releaseResult.IsFailure)
                {
                    return releaseResult;
                }

                continue;
            }

            if (decision.BatchToRelease is { } batch)
            {
                var releaseResult = await ReleaseBatchAsync(batch, ct);
                if (releaseResult.IsFailure)
                {
                    return releaseResult;
                }

                continue;
            }

            return Result.Success();
        }

        return Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
    }

    public async Task<Result> ReleaseCartAsync(
        ByeMoney.Domain.Modules.Purchases.Cart cart,
        Guid buyerId,
        CancellationToken ct)
    {
        var released = await cartPricing.TransitionAsync(
            new CartTransitionRequest(cart.ReservationId, cart.BuyerExternalUserId),
            "release",
            ct);

        await cartStore.RecordSynchronizationAsync(
            cart.Id,
            buyerId,
            released.IsSuccess,
            released.ErrorCode,
            cart.ReservationId,
            ct);

        return released;
    }

    private async Task<Result> ReleaseBatchAsync(
        ByeMoney.Domain.Modules.Purchases.CheckoutBatch batch,
        CancellationToken ct)
    {
        try
        {
            await batchReservations.Transition(batch, "release", ct);
            await batchTransaction.Run(batch, x => x.RecordRecovery(null, null), ct);
            return Result.Success();
        }
        catch (ReservationException ex)
        {
            logger.LogWarning(
                ex,
                "Permanent release failure for checkout batch {BatchId} with code {ErrorCode}.",
                batch.Id,
                ex.Error.Code);
            await batchTransaction.Run(batch, x => x.RecordRecovery(ex.Error.Code, null, manualReview: true), ct);
            return CheckoutBlockingFailure.Conflict(ex.Error.Error, CartErrorCodes.BatchConflict, batch.Id);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(
                ex,
                "Transient release failure for checkout batch {BatchId}.",
                batch.Id);
            await batchTransaction.Run(
                batch,
                x => x.RecordRecovery(
                    CartErrorCodes.BatchUnavailable,
                    DateTime.UtcNow.AddSeconds(Math.Min(300, 15 * (1 + x.RecoveryAttempts)))),
                ct);
            return Result.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
        }
    }
}
