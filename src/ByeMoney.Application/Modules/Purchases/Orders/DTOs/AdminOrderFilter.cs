namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

public sealed record AdminOrderFilter(
    int Page = 1, int PageSize = 20, DateTimeOffset? FromUtc = null, DateTimeOffset? ToUtc = null,
    string? FinancialStatus = null, string? DeliveryStatus = null, string? SourceType = null,
    string? BuyerExternalUserId = null, bool AwaitingShipment = false, bool NeedsCarrierAction = false,
    bool InTransit = false, string? OrderSearch = null, string? Search = null,
    string? ShippingOriginId = null)
{
    public OrderFilter ToFilter() => new(
        Page, PageSize, FromUtc, ToUtc, FinancialStatus, DeliveryStatus, SourceType);
}
