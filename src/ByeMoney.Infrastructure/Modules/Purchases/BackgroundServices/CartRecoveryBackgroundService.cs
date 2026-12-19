using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Infrastructure.Modules.Purchases.BackgroundServices;

public sealed class CartRecoveryBackgroundService(IServiceScopeFactory scopes, BatchRecoverySignal signal,
    ILogger<CartRecoveryBackgroundService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {

        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var scope = scopes.CreateScope();
                var batches = scope.ServiceProvider.GetRequiredService<ICheckoutBatchStore>();
                foreach (var read in await batches.GetPendingAsync(ct))
                {
                    try
                    {
                        using var batchScope = scopes.CreateScope();
                        await batchScope.ServiceProvider.GetRequiredService<BatchProcessor>().Recover(read, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        return;
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Batch recovery failed {BatchId}", read.Batch.Id);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Batch recovery cycle failed");
            }
            try
            {
                using var scope = scopes.CreateScope();
                var store = scope.ServiceProvider.GetRequiredService<ICartStore>();
                foreach (var cart in await store.GetPendingAsync(ct))
                {
                    try
                    {
                        using var itemScope = scopes.CreateScope();
                        await itemScope.ServiceProvider.GetRequiredService<CartService>().ProcessAsync(cart, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                    catch (Exception ex) { logger.LogError(ex, "Cart recovery failed for {CartId}", cart.Id); }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex) { logger.LogError(ex, "Cart recovery cycle failed"); }
            try
            {
                await signal.WaitAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
        }
    }
}
