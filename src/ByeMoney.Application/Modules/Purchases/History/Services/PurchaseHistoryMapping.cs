using ByeMoney.Application.Modules.Purchases.History.Constants;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.History.Services;

public static class PurchaseHistoryMapping
{
    public static string DeliveryStatus(CoursePurchaseStatus status) =>
        (status == CoursePurchaseStatus.NotificationSent
            ? PurchaseDeliveryStatus.Delivered
            : PurchaseDeliveryStatus.Pending).ToString();

    public static string DeliveryStatus(PhysicalDeliveryStatus status) =>
        (status == PhysicalDeliveryStatus.Delivered
            ? PurchaseDeliveryStatus.Delivered
            : PurchaseDeliveryStatus.Pending).ToString();

    private static string DeliveryStatus(PurchaseReadRow row) => row.PhysicalDelivery.HasValue
        ? DeliveryStatus(row.PhysicalDelivery.Value)
        : DeliveryStatus(row.Status);

    public static PurchaseListItem ToListItem(PurchaseReadRow row)
    {
        var isProduct = row.ItemType == ProductItemType.Product;
        return new PurchaseListItem(
            row.PurchaseId, row.CartId, row.ItemTitle, row.FinalAmountInNoor,
            row.PurchasedAtUtc, PurchaseFinancialStatus.Paid.ToString(), DeliveryStatus(row),
            row.ItemType.ToString(), row.ParentExternalId,
            row.ExternalItemId, row.Quantity,
            isProduct ? row.CancelledQuantity : 0,
            isProduct ? row.PhysicalDelivery?.ToString() : null);
    }

    public static AdminPurchaseListItem ToAdminListItem(PurchaseReadRow row)
    {
        var name = $"{row.BuyerFirstName} {row.BuyerLastName}".Trim();
        return new AdminPurchaseListItem(
            row.PurchaseId, row.CartId, row.ItemTitle, row.FinalAmountInNoor,
            row.PurchasedAtUtc, PurchaseFinancialStatus.Paid.ToString(), DeliveryStatus(row),
            row.BuyerExternalUserId, string.IsNullOrWhiteSpace(name) ? null : name,
            row.ItemType.ToString(), row.ParentExternalId);
    }

    public static PurchaseReceipt ToReceipt(PurchaseReceiptData data)
    {
        var cart = data.Cart;
        var summary = cart is null ? null : new PurchaseCartSummary(
            cart.Items.Sum(item => item.LineTotalInNoor),
            cart.ItemDiscountInNoor,
            cart.CouponDiscountInNoor,
            cart.Total,
            cart.ShippingAmountInNoor);

        if (data.PhysicalPurchase is { } physical)
        {
            var lineTotal = physical.UnitPriceInNoor * physical.Quantity;
            var discount = lineTotal - physical.PaidAmountInNoor;

            return new PurchaseReceipt(
                physical.Id.Value,
                physical.CartId,
                physical.LedgerTransactionId,
                physical.ExternalProductId,
                physical.ProductTitle,
                lineTotal,
                discount,
                cart?.CouponCode,
                physical.PaidAmountInNoor,
                physical.ReferenceRialPerNoorAtPurchaseTime,
                physical.CreatedAtUtc,
                PurchaseFinancialStatus.Paid.ToString(),
                DeliveryStatus(physical.DeliveryStatus),
                physical.DeliveredAtUtc,
                summary,
                ProductItemType.Product.ToString(),
                physical.ExternalParentId);
        }

        var purchase = data.Purchase!;
        var snapshot = purchase.Snapshot;
        var baseAmount = cart?.Items.FirstOrDefault(
            item => item.ExternalItemId == snapshot.ExternalProductId && item.ItemType == snapshot.ItemType)?.LineTotalInNoor;

        return new PurchaseReceipt(
            purchase.Id.Value,
            purchase.CartId,
            purchase.LedgerTransactionId,
            snapshot.ExternalProductId,
            snapshot.ProductTitle,
            baseAmount,
            baseAmount - snapshot.PriceInNoorAtPurchaseTime,
            cart?.CouponCode,
            snapshot.PriceInNoorAtPurchaseTime,
            snapshot.ReferenceRialPerNoorAtPurchaseTime,
            snapshot.PurchasedAt,
            PurchaseFinancialStatus.Paid.ToString(),
            DeliveryStatus(purchase.Status),
            purchase.CompletedAtUtc,
            summary,
            snapshot.ItemType.ToString(),
            snapshot.ExternalParentId);
    }
}

