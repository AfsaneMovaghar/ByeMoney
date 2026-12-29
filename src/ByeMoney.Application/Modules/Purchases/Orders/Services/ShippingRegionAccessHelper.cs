using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;

namespace ByeMoney.Application.Modules.Purchases.Orders.Services;

/// <summary>
/// اعمال فیلتر منطقهٔ ارسال روی سفارش‌های خوانده‌شده بر پایهٔ snapshot ثابت هر سبد.
/// سفارش‌های فاقد منطقه (قدیمی/دیجیتال) فقط برای مدیر غیرمحدود قابل دسترس‌اند.
/// </summary>
public static class ShippingRegionAccessHelper
{
    public static Guid? GetOrderRegionId(OrderSnapshot snapshot, OrderDetails details)
    {
        var cart = OrderShippingAddressFinder.FindCart(snapshot, details);
        return cart?.ShippingSnapshot?.RegionId;
    }

    public static bool CanAccessOrder(
        ShippingRegionAccessScope scope,
        OrderSnapshot snapshot,
        OrderDetails details)
    {
        if (!scope.IsRestricted)
        {
            return true;
        }

        return scope.CanAccessRegion(GetOrderRegionId(snapshot, details));
    }

    public static IReadOnlyList<OrderReadRow> FilterRows(
        IReadOnlyList<OrderReadRow> rows,
        OrderSnapshot snapshot,
        ShippingRegionAccessScope scope)
    {
        if (!scope.IsRestricted)
        {
            return rows;
        }

        return rows
            .Where(row => CanAccessOrder(scope, snapshot, row.Details))
            .ToArray();
    }
}
