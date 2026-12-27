namespace ByeMoney.Domain.Modules.Purchases;

public sealed record CheckoutBatchGroupQuote(
    string GroupKey,
    Guid CartId,
    Guid ReservationId,
    string? ShippingOriginId,
    string? ShippingOriginLabel,
    string? ShippingRuleLabel,
    int? ShippingOriginCityId,
    decimal? PackagingAmountInNoor,
    decimal? EstimatedCarrierCostIrr,
    bool RequestPostexPackaging,
    IReadOnlyList<CartQuoteItem> Items,
    CheckoutBatchTotals Totals,
    CartShippingSnapshot? ShippingSnapshot = null);

public sealed class CheckoutBatchGroup
{
    private CartQuoteItem[] _items = [];

    public Guid CheckoutBatchId { get; private set; }
    public Guid CartId { get; private set; }
    public Guid ReservationId { get; private set; }
    public string GroupKey { get; private set; } = null!;
    public string? ShippingOriginId { get; private set; }
    public string? ShippingOriginLabel { get; private set; }
    public string? ShippingRuleLabel { get; private set; }
    public int? ShippingOriginCityId { get; private set; }
    public decimal? PackagingAmountInNoor { get; private set; }
    public decimal? EstimatedCarrierCostIrr { get; private set; }
    public bool RequestPostexPackaging { get; private set; }
    public CartShippingSnapshot? ShippingSnapshot { get; private set; }
    public CheckoutBatchTotals Totals { get; private set; } = null!;
    public IReadOnlyList<CartQuoteItem> Items => Array.AsReadOnly(_items);

    private CheckoutBatchGroup()
    {
    }

    internal static CheckoutBatchGroup Freeze(CheckoutBatch batch, CheckoutBatchGroupQuote quote, ShippingAddress address)
    {
        var physical = quote.ShippingOriginId is not null;
        if (quote.CartId == Guid.Empty || quote.ReservationId == Guid.Empty ||
            quote.Items.Count == 0 ||
            quote.Items.Any(HasInvalidLineFacts) ||
            quote.Items.DistinctBy(x => x.ExternalItemId.Trim(), StringComparer.Ordinal).Count() != quote.Items.Count ||
            !IsWholeNonNegative(quote.Totals.ShippingAmountInNoor) ||
            quote.Totals.ShippingAmountInNoor > MaximumCartNoor ||
            !HasValidDeliveryFacts(quote, physical))
        {
            throw new ArgumentException("Invalid checkout group.", nameof(quote));
        }

        var group = new CheckoutBatchGroup
        {
            CheckoutBatchId = batch.Id,
            CartId = quote.CartId,
            ReservationId = quote.ReservationId,
            GroupKey = quote.GroupKey,
            ShippingOriginId = quote.ShippingOriginId,
            ShippingOriginLabel = quote.ShippingOriginLabel,
            ShippingRuleLabel = quote.ShippingRuleLabel,
            ShippingOriginCityId = quote.ShippingOriginCityId,
            PackagingAmountInNoor = quote.PackagingAmountInNoor,
            EstimatedCarrierCostIrr = quote.EstimatedCarrierCostIrr,
            RequestPostexPackaging = quote.RequestPostexPackaging,
            ShippingSnapshot = quote.ShippingSnapshot is null
                ? null
                : quote.ShippingSnapshot with { Sender = quote.ShippingSnapshot.Sender with { } },
            Totals = quote.Totals,
            _items = quote.Items
                .Select(x => x with
                {
                    ExternalItemId = x.ExternalItemId.Trim(),
                    ParentExternalId = x.ParentExternalId?.Trim()
                })
                .OrderBy(x => CheckoutBatch.ItemTypeKey(x.Type), StringComparer.Ordinal)
                .ThenBy(x => x.ExternalItemId, StringComparer.Ordinal)
                .ToArray()
        };

        var priced = group.CreateQuotedCart(batch, address);
        if (quote.Totals != new CheckoutBatchTotals(priced.OriginalTotal, priced.ItemDiscountInNoor,
                priced.CouponDiscountInNoor, priced.ShippingAmountInNoor, priced.Total))
        {
            throw new ArgumentException("Checkout group totals do not match the lines.", nameof(quote));
        }

        return group;
    }

    internal Cart CreateQuotedCart(CheckoutBatch batch, ShippingAddress? address)
    {
        var cart = Cart.Create(CartId, batch.BuyerId.Value, batch.BuyerExternalUserId,
            _items.Select(x => new CartItemInput(x.ExternalItemId, x.Type, x.Quantity)).ToArray(),
            batch.CouponCode, batch.ScopeId);
        cart.SetQuote(_items, Totals.ShippingAmountInNoor, ShippingRuleLabel, address is null ? null : address with { },
            ShippingOriginId, ShippingOriginLabel, ShippingOriginCityId, PackagingAmountInNoor,
            EstimatedCarrierCostIrr, RequestPostexPackaging,
            ShippingSnapshot is null ? null : ShippingSnapshot with { Sender = ShippingSnapshot.Sender with { } });
        return cart;
    }

    private const decimal MaximumCartNoor = 99999999999999m;
    private const decimal MaximumCarrierCostIrr = 999999999999999999m;

    private static bool HasInvalidLineFacts(CartQuoteItem item) =>
        item.ParentExternalId?.Trim().Length > 100 ||
        (item.UnitSupplyCostAmount is null && item.UnitSupplyCostCurrency is not null) ||
        (item.UnitSupplyCostAmount is { } cost &&
            (cost < 0 || cost >= MaximumCartNoor + 1m || decimal.Round(cost, 4) != cost ||
             string.IsNullOrWhiteSpace(item.UnitSupplyCostCurrency) || item.UnitSupplyCostCurrency.Length > 10));

    private static bool HasValidDeliveryFacts(CheckoutBatchGroupQuote quote, bool physical)
    {
        if (quote.ShippingOriginLabel?.Length > Cart.ShippingOriginLabelMaxLength ||
            quote.ShippingRuleLabel?.Length > 200)
        {
            return false;
        }

        if (physical)
        {
            var origin = quote.ShippingOriginId!;
            var snapshotValid = quote.ShippingSnapshot is null ||
                (quote.ShippingOriginCityId is null &&
                 quote.ShippingSnapshot.IsValidForFreeze() &&
                 quote.ShippingSnapshot.BaseShippingAmountInNoor + quote.PackagingAmountInNoor.GetValueOrDefault() == quote.Totals.ShippingAmountInNoor);
            return !string.IsNullOrWhiteSpace(origin) && origin == origin.Trim() &&
                origin.Length <= Cart.ShippingOriginIdMaxLength && quote.GroupKey == $"origin:{origin}" &&
                (quote.ShippingOriginCityId is null or > 0) &&
                snapshotValid &&
                IsWholeNonNegative(quote.PackagingAmountInNoor) &&
                quote.PackagingAmountInNoor.GetValueOrDefault() <= quote.Totals.ShippingAmountInNoor &&
                IsWholeNonNegative(quote.EstimatedCarrierCostIrr) &&
                quote.EstimatedCarrierCostIrr.GetValueOrDefault() <= MaximumCarrierCostIrr &&
                quote.Items.All(x => x.Type == ProductItemType.Product && x.Parcel is { IsComplete: true });
        }

        return quote.GroupKey == "digital" && quote.ShippingOriginLabel is null &&
            quote.ShippingRuleLabel is null && quote.ShippingOriginCityId is null &&
            quote.PackagingAmountInNoor is null && quote.EstimatedCarrierCostIrr is null &&
            quote.ShippingSnapshot is null &&
            !quote.RequestPostexPackaging && quote.Totals.ShippingAmountInNoor == 0 &&
            quote.Items.All(x => x.Type != ProductItemType.Product && x.Parcel is null);
    }

    private static bool IsWholeNonNegative(decimal? amount) =>
        amount is null || (amount.Value >= 0 && amount.Value == decimal.Truncate(amount.Value));
}

