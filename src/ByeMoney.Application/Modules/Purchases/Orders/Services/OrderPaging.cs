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
        string? orderSearch = null,
        string? search = null,
        IReadOnlyDictionary<Guid, OrderBuyer>? buyers = null,
        string? shippingOriginId = null)
    {
        var classified = OrderSearchNormalization.Classify(search, orderSearch);
        var legacyOrder = !string.IsNullOrWhiteSpace(search) && !string.IsNullOrWhiteSpace(orderSearch)
            ? OrderSearchNormalization.ClassifyLegacyOrderSearch(orderSearch)
            : null;

        var filtered = rows.Where(row =>
            MatchesBaseFilters(row.Details, filter) &&
            (!awaitingShipment || AwaitsShipment(row.Details)) &&
            (!needsCarrierAction || NeedsCarrierAction(row.Details)) &&
            (!inTransit || IsInTransit(row.Details)) &&
            MatchesShippingOrigin(row.Details, shippingOriginId) &&
            MatchesClassifiedSearch(row, classified, buyers) &&
            (legacyOrder is null || MatchesClassifiedSearch(row, legacyOrder, buyers))).ToArray();
        var items = filtered.OrderByDescending(row => row.Details.CreatedAtUtc)
            .ThenByDescending(row => row.Details.OrderId, StringComparer.Ordinal)
            .Skip((filter.Page - 1) * filter.PageSize).Take(filter.PageSize).ToArray();
        return new PurchasePage<OrderReadRow>(items, filter.Page, filter.PageSize, filtered.Length);
    }

    public static bool MatchesBaseFilters(OrderDetails details, OrderFilter filter) =>
        (!filter.FromUtc.HasValue || details.CreatedAtUtc >= filter.FromUtc.Value.UtcDateTime) &&
        (!filter.ToUtc.HasValue || details.CreatedAtUtc < filter.ToUtc.Value.UtcDateTime) &&
        (filter.FinancialStatus is null || details.FinancialStatus == filter.FinancialStatus) &&
        (filter.DeliveryStatus is null || details.DeliveryStatus == filter.DeliveryStatus) &&
        (filter.SourceType is null || details.SourceType == filter.SourceType);

    public static bool MatchesShippingOrigin(OrderDetails details, string? shippingOriginId)
    {
        if (string.IsNullOrWhiteSpace(shippingOriginId))
        {
            return true;
        }

        return string.Equals(details.ShippingOriginId, shippingOriginId.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesClassifiedSearch(
        OrderReadRow row,
        ClassifiedOrderSearch classified,
        IReadOnlyDictionary<Guid, OrderBuyer>? buyers = null)
    {
        if (classified.PaymentTerm is { } term && row.GatewayTopUps?.Any(t =>
            string.Equals(t.ClientReferenceCode, term, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(t.ExternalTransactionId, term, StringComparison.Ordinal) ||
            string.Equals(t.BankReferenceNumber, term, StringComparison.Ordinal)) == true)
            return true;

        switch (classified.Kind)
        {
            case OrderSearchKind.None:
                return true;
            case OrderSearchKind.OrderId:
                return MatchesOrderSearch(row.Details.OrderId, classified.NormalizedTerm, classified.AllowOrderPrefixMatch);
            case OrderSearchKind.Phone:
                return buyers is not null &&
                    buyers.TryGetValue(row.BuyerId, out var phoneBuyer) &&
                    OrderSearchNormalization.MatchesPhone(phoneBuyer.Phone, classified.PhoneVariants);
            case OrderSearchKind.BuyerName:
                return buyers is not null &&
                    buyers.TryGetValue(row.BuyerId, out var nameBuyer) &&
                    OrderSearchNormalization.MatchesBuyerName(nameBuyer.DisplayName, classified.NormalizedTerm);
            default:
                return true;
        }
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

    public static bool NeedsCarrierAction(OrderDetails order) =>
        OrderCarrierReturnStatus.For(order) == OrderCarrierReturnStatus.PendingReview ||
        OrderCarrierAlertStatus.For(order) == OrderCarrierAlertStatus.PendingReview ||
        OrderClosedParcelRefundStatus.For(order) == ClosedParcelRefundStatuses.NotRefunded;

    public static bool IsInTransit(OrderDetails order) =>
        order.FinancialStatus == OrderFinancialStatus.Paid.ToString() &&
        !AwaitsShipment(order) &&
        order.Items.Any(item =>
            item.ItemType == nameof(ProductItemType.Product) &&
            item.CancelledQuantity < item.Quantity &&
            item.PhysicalDeliveryStatus == nameof(PhysicalDeliveryStatus.Shipped));
}
