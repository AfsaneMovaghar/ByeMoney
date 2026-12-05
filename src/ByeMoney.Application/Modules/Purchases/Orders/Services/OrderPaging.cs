using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Constants;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Orders.Services;

public static class OrderPaging
{

    /// <summary>
    /// <paramref name="awaitingShipment"/>، <paramref name="needsCarrierAction"/> و <paramref name="inTransit"/> فقط برای فهرست ادمین هستند:
    /// اولی سفارش‌های Paid با حداقل یک قلم کالای ارسال‌نشده و لغو‌نشده، دومی سفارش‌های دارای برگشتی/هشدار
    /// تعیین‌تکلیف‌نشده یا قلم بسته‌شده بدون تسویهٔ نیازمند برگشت دستی نور و سومی سفارش‌های Paid در حال ارسال
    /// (دارای حداقل یک قلم کالای Shipped و بدون قلم ارسال‌نشده) را نگه می‌دارد.
    /// </summary>
    public static PurchasePage<OrderReadRow> Page(
        IReadOnlyList<OrderReadRow> rows,
        OrderFilter filter,
        bool awaitingShipment = false,
        bool needsCarrierAction = false,
        bool inTransit = false,
        string? orderSearch = null)
    {
        var (normalizedSearch, allowPrefixMatch) = NormalizeOrderSearch(orderSearch);
        var filtered = rows.Where(row =>
            (!filter.FromUtc.HasValue || row.Details.CreatedAtUtc >= filter.FromUtc.Value.UtcDateTime) &&
            (!filter.ToUtc.HasValue || row.Details.CreatedAtUtc < filter.ToUtc.Value.UtcDateTime) &&
            (filter.FinancialStatus is null || row.Details.FinancialStatus == filter.FinancialStatus) &&
            (filter.DeliveryStatus is null || row.Details.DeliveryStatus == filter.DeliveryStatus) &&
            (filter.SourceType is null || row.Details.SourceType == filter.SourceType) &&
            (!awaitingShipment || AwaitsShipment(row.Details)) &&
            (!needsCarrierAction || NeedsCarrierAction(row.Details)) &&
            (!inTransit || IsInTransit(row.Details)) &&
            (normalizedSearch is null || MatchesOrderSearch(row.Details.OrderId, normalizedSearch, allowPrefixMatch))).ToArray();
        var items = filtered.OrderByDescending(row => row.Details.CreatedAtUtc)
            .ThenByDescending(row => row.Details.OrderId, StringComparer.Ordinal)
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToArray();
        return new PurchasePage<OrderReadRow>(items, filter.Page, filter.PageSize, filtered.Length);
    }

    private static (string? Normalized, bool AllowPrefixMatch) NormalizeOrderSearch(string? orderSearch)
    {
        if (string.IsNullOrWhiteSpace(orderSearch))
        {
            return (null, false);
        }

        var normalized = orderSearch.Trim();
        if (normalized.StartsWith('#'))
        {
            normalized = normalized[1..];
        }

        normalized = normalized.ToLowerInvariant();
        var allowPrefixMatch = normalized.Length >= 4 && normalized.All(c => char.IsAsciiHexDigit(c) || c == '-');
        return (normalized, allowPrefixMatch);
    }

    private static bool MatchesOrderSearch(string orderId, string normalizedSearch, bool allowPrefixMatch)
    {
        if (string.Equals(orderId, normalizedSearch, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var colonIndex = orderId.IndexOf(':');
        if (colonIndex < 0)
        {
            return false;
        }

        var guidPart = orderId.AsSpan(colonIndex + 1);
        return guidPart.Equals(normalizedSearch, StringComparison.OrdinalIgnoreCase) ||
            (allowPrefixMatch && guidPart.StartsWith(normalizedSearch, StringComparison.OrdinalIgnoreCase));
    }

    public static bool AwaitsShipment(OrderDetails order) =>
        order.FinancialStatus == OrderFinancialStatus.Paid.ToString() &&
        order.Items.Any(item =>
            item.ItemType == nameof(ProductItemType.Product) &&
            item.CancelledQuantity < item.Quantity &&
            item.PhysicalDeliveryStatus is not (nameof(PhysicalDeliveryStatus.Shipped) or
                nameof(PhysicalDeliveryStatus.Delivered)));

    private static bool NeedsCarrierAction(OrderDetails order) =>
        OrderCarrierReturnStatus.For(order) == OrderCarrierReturnStatus.PendingReview ||
        OrderCarrierAlertStatus.For(order) == OrderCarrierAlertStatus.PendingReview ||
        OrderClosedParcelRefundStatus.For(order) == ClosedParcelRefundStatuses.NotRefunded;

    private static bool IsInTransit(OrderDetails order) =>
        order.FinancialStatus == OrderFinancialStatus.Paid.ToString() &&
        !AwaitsShipment(order) &&
        order.Items.Any(item =>
            item.ItemType == nameof(ProductItemType.Product) &&
            item.CancelledQuantity < item.Quantity &&
            item.PhysicalDeliveryStatus == nameof(PhysicalDeliveryStatus.Shipped));
}
