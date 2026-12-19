namespace ByeMoney.Domain.Modules.Purchases;

public sealed record CheckoutBatchTotals(
    decimal OriginalTotalInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal ShippingAmountInNoor,
    decimal PriceInNoor)
{
    internal static CheckoutBatchTotals For(IEnumerable<CheckoutBatchGroup> groups) => new(
        groups.Sum(x => x.Totals.OriginalTotalInNoor),
        groups.Sum(x => x.Totals.ItemDiscountInNoor),
        groups.Sum(x => x.Totals.CouponDiscountInNoor),
        groups.Sum(x => x.Totals.ShippingAmountInNoor),
        groups.Sum(x => x.Totals.PriceInNoor));
}
