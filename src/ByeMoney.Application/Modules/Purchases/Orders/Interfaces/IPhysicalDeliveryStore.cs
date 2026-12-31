using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Orders.Interfaces;

/// <summary>
/// اجرای تغییر وضعیت تحویل زیر همان قفل‌های خریدار و سبدِ لغو کالای فیزیکی،
/// تا ارسال و لغو یک قلم هرگز هم‌زمان اثر نگذارند.
/// </summary>
public interface IPhysicalDeliveryStore
{
    Task<PhysicalPurchaseOwner?> FindOwnerAsync(Guid purchaseId, CancellationToken ct);

    /// <summary>مالک سبد؛ برای تأیید دریافت خریدار روی کل سفارش (سطح سبد) لازم است.</summary>
    Task<PhysicalPurchaseOwner?> FindCartOwnerAsync(Guid cartId, CancellationToken ct);

    Task<Cart?> GetCartForUpdateAsync(Guid cartId, CancellationToken ct) => Task.FromResult<Cart?>(null);

    /// <summary>همهٔ اقلام کالای فیزیکی یک سبد، همراه برای تغییر وضعیت (tracked).</summary>
    Task<IReadOnlyList<PhysicalProductPurchase>> GetPurchasesAsync(Guid cartId, CancellationToken ct);

    /// <summary>نسخهٔ ثابت آدرس تحویل سبد؛ برای ساخت مرسوله نزد واسط پستی.</summary>
    Task<ShippingAddress?> GetCartShippingAddressAsync(Guid cartId, CancellationToken ct);

    /// <summary>شناسهٔ مبدأ فریزشدهٔ سبد؛ باید با پروفایل فرستندهٔ واسط یکی باشد.</summary>
    Task<string?> GetCartShippingOriginIdAsync(Guid cartId, CancellationToken ct);

    /// <summary>شهر مبدأ فریزشده؛ null یعنی سفارش قدیمی و مانع ساخت مرسوله نیست.</summary>
    Task<int?> GetCartShippingOriginCityIdAsync(Guid cartId, CancellationToken ct);

    /// <summary>درخواست بسته‌بندی پستکس فریزشدهٔ سبد؛ سفارش قدیمی پیش‌فرض false دارد.</summary>
    Task<bool> GetCartRequestPostexPackagingAsync(Guid cartId, CancellationToken ct) =>
        Task.FromResult(false);

    /// <summary>
    /// snapshot ثابت ارسال (منطقه، کد مقصد، فرستنده، تنظیمات و اجزای محاسبه) برای مسیر جدید facts؛
    /// برای سفارش‌های legacy مقدار null برمی‌گردد.
    /// </summary>
    Task<CartShippingSnapshot?> GetCartShippingSnapshotAsync(Guid cartId, CancellationToken ct) =>
        Task.FromResult<CartShippingSnapshot?>(null);

    /// <summary>
    /// شناسهٔ منطقهٔ ارسال ثبت‌شده در snapshot سبد؛ برای سفارش‌های legacy یا دیجیتال مقدار null برمی‌گردد.
    /// </summary>
    Task<Guid?> GetCartShippingRegionIdAsync(Guid cartId, CancellationToken ct) =>
        Task.FromResult<Guid?>(null);

    /// <summary>
    /// قلم‌های Shipped با زمان ارسال تا <paramref name="shippedAtOrBeforeUtc"/>؛ قدیمی‌ترها اول برمی‌گردند.
    /// <paramref name="providers"/> کلیدهای منبع برای استعلام بیرونی است؛ فهرست خالی یعنی همهٔ منابع.
    /// وقتی <paramref name="excludeOpenCarrierAlerts"/> درست است، هشدار حل‌نشده و بسته‌شده بدون تسویه برنمی‌گردند.
    /// </summary>
    Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetShippedAsync(
        DateTime shippedAtOrBeforeUtc,
        IReadOnlyCollection<string> providers,
        int limit,
        bool excludeOpenCarrierAlerts,
        CancellationToken ct);

    /// <summary>
    /// قلم‌های «آماده‌سازی» که شناسهٔ ارجاع واسط دارند و کد پستی واقعی هنوز نیامده است.
    /// </summary>
    Task<IReadOnlyList<PhysicalDeliveryCandidate>> GetPreparingWithCarrierReferenceAsync(
        IReadOnlyCollection<string> providers, int limit, CancellationToken ct);

    /// <summary>
    /// بررسی می‌کند که شناسهٔ مرسولهٔ یک واسط پستی قبلاً به سبد دیگری متصل نشده باشد.
    /// </summary>
    Task<bool> IsProviderParcelAssignedToAnotherCartAsync(
        string provider, string providerParcelId, Guid cartId, CancellationToken ct) =>
        Task.FromResult(false);

    Task<bool> HasSettledOrderAsync(Guid cartId, IReadOnlyCollection<Guid> purchaseIds, CancellationToken ct) =>
        Task.FromResult(false);

    Task<T> ExecuteLockedAsync<T>(Guid buyerId, Guid cartId, Func<Task<T>> work, CancellationToken ct);

    /// <summary>
    /// ثبت یا اصلاح هزینهٔ واقعی حمل روی سبد. مقدار خالی یا تکراری دادهٔ موجود را تغییر نمی‌دهد.
    /// </summary>
    Task RecordActualCarrierCostAsync(
        Guid cartId, decimal? actualCostIrr, string? currency, DateTime recordedAtUtc, CancellationToken ct) =>
        Task.CompletedTask;

    /// <summary>
    /// ثبت شناسهٔ ادمینی که آخرین تغییر را روی سفارش انجام داده است.
    /// </summary>
    Task RecordLastEditedByAdminAsync(
        Guid cartId, Guid adminUserId, DateTime editedAtUtc, CancellationToken ct) =>
        Task.CompletedTask;
}

/// <summary>قلم نامزد تغییر خودکار وضعیت تحویل؛ بدون ردیابی تا خواندن داخل قفل انجام شود.</summary>
public sealed record PhysicalDeliveryCandidate(
    Guid PurchaseId, Guid BuyerId, Guid CartId,
    string? TrackingCode, string? TrackingProvider, string? ProviderParcelId, DateTime? ShippedAtUtc,
    string? TrackingUrl = null);
