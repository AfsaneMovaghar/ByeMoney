using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderCounts;

public sealed class GetAdminOrderCountsQueryHandler(
    IOrderReader reader,
    ICurrentUserService currentUser,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<GetAdminOrderCountsQuery, AdminOrderCounts>
{
    private static readonly string PaidStatus = OrderFinancialStatus.Paid.ToString();
    private static readonly HashSet<string> PendingStatuses = new(StringComparer.Ordinal)
    {
        OrderFinancialStatus.Processing.ToString(),
        OrderFinancialStatus.AwaitingPayment.ToString(),
        OrderFinancialStatus.RequiresReview.ToString(),
    };
    private static readonly HashSet<string> CanceledStatuses = new(StringComparer.Ordinal)
    {
        OrderFinancialStatus.Failed.ToString(),
        OrderFinancialStatus.Expired.ToString(),
    };

    private Guid BuyerId => currentUser.UserId
        ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);

    public async Task<AdminOrderCounts> Handle(GetAdminOrderCountsQuery request, CancellationToken ct)
    {
        _ = BuyerId;
        var classified = OrderSearchNormalization.Classify(request.Filter.Search, request.Filter.OrderSearch);
        var legacyOrder = !string.IsNullOrWhiteSpace(request.Filter.Search) &&
                          !string.IsNullOrWhiteSpace(request.Filter.OrderSearch)
            ? OrderSearchNormalization.ClassifyLegacyOrderSearch(request.Filter.OrderSearch)
            : null;

        var snapshot = classified.Kind == OrderSearchKind.None
            ? await reader.ReadAsync(null, request.Filter.BuyerExternalUserId, FinancialScope.TarheElahi, ct)
            : await reader.ReadAsync(null, request.Filter.BuyerExternalUserId, FinancialScope.TarheElahi, classified, ct);

        var buyers = snapshot.Buyers.ToDictionary(buyer => buyer.Id);
        var baseFilter = request.Filter.ToFilter() with { FinancialStatus = null, DeliveryStatus = null };
        var scope = regionAccess is null
            ? ShippingRegionAccessScope.Unrestricted
            : await regionAccess.GetScopeAsync(ct);
        var rows = ShippingRegionAccessHelper.FilterRows(
            OrderMapping.Build(snapshot, includeAdminResolutionDetails: true),
            snapshot,
            scope);

        int action = 0, awaitingShipment = 0, needsCarrierAction = 0, inTransit = 0;
        int all = 0, paid = 0, pending = 0, canceled = 0;

        foreach (var row in rows)
        {
            if (!OrderPaging.MatchesBaseFilters(row.Details, baseFilter)) continue;
            if (!OrderPaging.MatchesShippingOrigin(row.Details, request.Filter.ShippingOriginId)) continue;
            if (!OrderPaging.MatchesClassifiedSearch(row, classified, buyers)) continue;
            if (legacyOrder is not null && !OrderPaging.MatchesClassifiedSearch(row, legacyOrder, buyers)) continue;

            all++;
            var status = row.Details.FinancialStatus;
            if (status == PaidStatus) paid++;
            else if (PendingStatuses.Contains(status)) pending++;
            else if (CanceledStatuses.Contains(status)) canceled++;

            var awaits = OrderPaging.AwaitsShipment(row.Details);
            var carrier = OrderPaging.NeedsCarrierAction(row.Details);
            if (awaits) awaitingShipment++;
            if (carrier) needsCarrierAction++;
            if (awaits || carrier) action++;
            if (OrderPaging.IsInTransit(row.Details)) inTransit++;
        }

        return new AdminOrderCounts(
            action, awaitingShipment, needsCarrierAction, inTransit, all, paid, pending, canceled);
    }
}
