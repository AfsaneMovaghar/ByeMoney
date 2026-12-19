namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

// رخداد فقط نوبت خواندن پایگاه را جلو می‌اندازد. مجوز برداشت از پایگاه خوانده می‌شود.
public sealed class BatchRecoverySignal : IDisposable
{
    private readonly SemaphoreSlim _pending = new(0, 1);

    public void Wake()
    {
        lock (_pending)
        {
            if (_pending.CurrentCount == 0)
            {
                _pending.Release();
            }
        }
    }

    public Task WaitAsync(CancellationToken ct) => _pending.WaitAsync(TimeSpan.FromSeconds(15), ct);

    public void Dispose() => _pending.Dispose();
}
