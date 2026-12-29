using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Settlements.DTOs;
using ByeMoney.Application.Modules.Purchases.Settlements.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetOrderSettlementPreview;

public sealed class GetOrderSettlementPreviewQueryHandler(
    OrderSettlementCandidateService candidates,
    ICurrentUserService currentUser,
    IShippingRegionAccessService? regionAccess = null) :
    IRequestHandler<GetOrderSettlementPreviewQuery, OrderSettlementPreviewResponse>
{
    public async Task<OrderSettlementPreviewResponse> Handle(GetOrderSettlementPreviewQuery request, CancellationToken ct)
    {
        _ = currentUser.UserId
            ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        var orders = await candidates.GetUnsettledAsync(FinancialScope.TarheElahi, ct);
        var pageItems = orders
            .Skip((request.Page - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToArray();

        return new OrderSettlementPreviewResponse(
            orders.Count,
            orders.Sum(order => order.RegularNetAmountInNoor),
            orders.Sum(order => order.GiftNetAmountInNoor),
            orders.Sum(order => order.NetAmountInNoor),
            OrderSettlementPreviewToken.Compute(FinancialScope.TarheElahi, orders),
            new PurchasePage<SettlementOrderResponse>(pageItems, request.Page, request.PageSize, orders.Count));
    }
}
