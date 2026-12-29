using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrderAccessScope;

public sealed record AdminOrderAccessScopeResponse(
    bool IsRestricted,
    IReadOnlyList<Guid> AllowedRegionIds,
    IReadOnlyList<string> AllowedRegionCodes);

public sealed record GetAdminOrderAccessScopeQuery : IRequest<AdminOrderAccessScopeResponse>;

public sealed class GetAdminOrderAccessScopeQueryHandler(
    IShippingOriginStore originStore,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<GetAdminOrderAccessScopeQuery, AdminOrderAccessScopeResponse>
{
    public async Task<AdminOrderAccessScopeResponse> Handle(
        GetAdminOrderAccessScopeQuery request,
        CancellationToken ct)
    {
        if (regionAccess is null)
        {
            return new AdminOrderAccessScopeResponse(false, [], []);
        }

        var scope = await regionAccess.GetScopeAsync(ct);
        if (!scope.IsRestricted)
        {
            return new AdminOrderAccessScopeResponse(false, [], []);
        }

        var regions = await originStore.GetRegionsForSellerAsync(FinancialScope.TarheElahi, ct);
        var allowed = regions
            .Where(r => scope.AllowedRegionIds.Contains(r.Id.Value))
            .OrderBy(r => r.Code)
            .ToArray();

        return new AdminOrderAccessScopeResponse(
            IsRestricted: true,
            AllowedRegionIds: allowed.Select(r => r.Id.Value).ToArray(),
            AllowedRegionCodes: allowed.Select(r => r.Code).ToArray());
    }
}
