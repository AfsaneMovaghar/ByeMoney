using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using Microsoft.Extensions.Logging;
using static ByeMoney.Domain.Modules.Purchases.CheckoutBatchStatus;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

public sealed class BatchProcessor(ICheckoutBatchStore store, IBatchTransaction tx,
    IBatchReservations remote, ILogger<BatchProcessor> logger, IShippingOriginCityReader? cities = null, FactsCheckoutPricing? factsPricing = null)
{
    public async Task Recover(CheckoutBatchRead read, CancellationToken ct)
    {
        var claimed = false;
        await tx.Run(read.Batch, batch =>
        {
            batch.RecordRecovery(null, DateTime.UtcNow.AddMinutes(1));
            claimed = true;
        }, ct);
        if (claimed)
        {
            await Process(await Reload(read.Batch, ct), ct);
        }
    }

    public async Task<CheckoutBatchRead> Process(CheckoutBatchRead read, CancellationToken ct,
        Guid? accepted = null, bool cancel = false, bool interactive = false)
    {
        for (var step = 0; step < 4; step++)
        {
            var b = read.Batch;
            var sync = b.SyncStatus is CheckoutBatchSyncStatus.CommitPending or CheckoutBatchSyncStatus.ReleasePending;
            if (!b.IsActive && !sync)
            {
                break;
            }
            try
            {
                if (sync)
                {
                    await remote.Transition(b, b.Status == Paid ? "commit" : "release", ct);
                    await tx.Run(b, x => x.RecordRecovery(null, null), ct);
                }
                else if (b.ExpiresAtUtc <= DateTime.UtcNow)
                {
                    await tx.Run(b, x => x.Close(Expired, "RESERVATION_EXPIRED"), ct);
                }
                else if (cancel && b.Status is Preparing or Ready)
                {
                    await tx.Run(b, x => x.Close(Cancelled, null), ct);
                }
                else if (b.Status == Preparing)
                {
                    var reserved = b.UseShippingFacts
                        ? await factsPricing!.PrepareBatchAsync(b, ct)
                        : await remote.Prepare(b, ct);
                    foreach (var group in reserved.Quote.Groups)
                    {
                        var facts = reserved.Details.Single(x => x.GroupKey == group.GroupKey);
                        if (!b.UseShippingFacts && !CartService.OriginMatches(cities, group.ShippingOriginId, facts.ShippingOriginCityId))
                        {
                            throw new ReservationException(new("ORIGIN_INVALID", CartErrors.OriginCityMismatch, b.Id, []));
                        }
                    }
                    await tx.Run(b, reserved.Freeze, ct);
                }
                else if (b.Status == Ready && accepted != b.QuoteVersion ||
                         b.Status == AwaitingTopUp && read.TopUp is { Status: TopUpStatus.Pending, IsUnderReview: false })
                {
                    break;
                }
                else
                {
                    if (b.Status is Ready or Finalizing)
                    {
                        await remote.Transition(b, "check", ct);
                    }
                    await tx.Pay(b, BatchSettlement.Apply, ct);
                }
            }
            catch (ReservationException ex)
            {
                await tx.Run(b, x =>
                {
                    if (sync)
                    {
                        x.RecordRecovery(ex.Error.Code, null, true);
                    }
                    else
                    {
                        x.Close(Failed, ex.Error.Code);
                    }
                }, ct);
                var outcome = await Reload(b, ct);
                if (interactive && !sync && outcome.Batch.Status == Failed && outcome.Batch.ReasonCode == ex.Error.Code)
                {
                    throw;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Batch processing interrupted {BatchId} {Stage}", b.Id, b.Status);
                var latest = await Reload(b, ct);
                if (latest.Batch.Version != b.Version)
                {
                    read = latest;
                    continue;
                }
                await tx.Run(b, x => x.RecordRecovery("BATCH_UNAVAILABLE",
                    DateTime.UtcNow.AddSeconds(Math.Min(300, 15 * (1 + x.RecoveryAttempts)))), ct);
                if (b.Status == Ready && interactive)
                {
                    throw;
                }
                return await Reload(b, ct);
            }
            read = await Reload(b, ct);
        }
        return read;
    }

    private async Task<CheckoutBatchRead> Reload(CheckoutBatch b, CancellationToken ct) =>
        await store.FindAsync(b.Id, b.BuyerId.Value, b.ScopeId, ct) ?? throw new InvalidOperationException();
}




