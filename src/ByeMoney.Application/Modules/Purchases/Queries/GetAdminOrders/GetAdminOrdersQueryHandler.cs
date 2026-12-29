using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrders;

public sealed class GetAdminOrdersQueryHandler(
    IOrderReader reader,
    ICurrentUserService currentUser,
    IShippingRegionAccessService? regionAccess = null) :
    IRequestHandler<GetAdminOrdersQuery, PurchasePage<AdminOrderListItem>>
{
    private Guid BuyerId => currentUser.UserId
        ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);

    public async Task<PurchasePage<AdminOrderListItem>> Handle(GetAdminOrdersQuery request, CancellationToken ct)
    {
        _ = BuyerId;
        var classified = OrderSearchNormalization.Classify(request.Filter.Search, request.Filter.OrderSearch);
        var snapshot = classified.Kind == OrderSearchKind.None
            ? await reader.ReadAsync(null, request.Filter.BuyerExternalUserId, FinancialScope.TarheElahi, ct)
            : await reader.ReadAsync(null, request.Filter.BuyerExternalUserId, FinancialScope.TarheElahi, classified, ct);
        var buyers = snapshot.Buyers.ToDictionary(buyer => buyer.Id);
        var scope = regionAccess is null
            ? ShippingRegionAccessScope.Unrestricted
            : await regionAccess.GetScopeAsync(ct);
        var visibleRows = ShippingRegionAccessHelper.FilterRows(
            OrderMapping.Build(snapshot, includeAdminResolutionDetails: true),
            snapshot,
            scope);
        var page = OrderPaging.Page(
            visibleRows,
            request.Filter.ToFilter(),
            request.Filter.AwaitingShipment,
            request.Filter.NeedsCarrierAction,
            request.Filter.InTransit,
            request.Filter.OrderSearch,
            request.Filter.Search,
            buyers,
            request.Filter.ShippingOriginId);
        var refundsByCart = OrderRefunds.ByCart(snapshot);
        var items = page.Items.Select(row =>
        {
            var order = row.Details;
            var buyer = buyers[row.BuyerId];
            var refunded = OrderRefunds.For(order, refundsByCart);
            var carrierReturnStatus = OrderCarrierReturnStatus.For(order);
            var carrierAlertStatus = OrderCarrierAlertStatus.For(order);
            var closedParcelRefundStatus = OrderClosedParcelRefundStatus.For(order);
            var needsShipment = OrderPaging.AwaitsShipment(order);

            return new AdminOrderListItem(order.OrderId, order.SourceType, order.CartId,
                order.CreatedAtUtc, order.UpdatedAtUtc, order.FinancialStatus, order.DeliveryStatus,
                order.FinalAmountInNoor, order.ItemCount, order.TopUps.Count, buyer.ExternalUserId,
                string.IsNullOrWhiteSpace(buyer.DisplayName) ? null : buyer.DisplayName, refunded,
                carrierReturnStatus, carrierAlertStatus, closedParcelRefundStatus, needsShipment, order.SharedCheckout, order.ShippingOriginLabel);
        }).ToArray();
        return new PurchasePage<AdminOrderListItem>(items, page.Page, page.PageSize, page.TotalCount);
    }
}
