using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;

public sealed record ListShippingRegionOperatorsQuery(Guid RegionId)
    : IRequest<Result<IReadOnlyList<ShippingRegionOperatorResponse>>>;

public sealed class ListShippingRegionOperatorsQueryHandler(
    IShippingRegionOperatorStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<ListShippingRegionOperatorsQuery, Result<IReadOnlyList<ShippingRegionOperatorResponse>>>
{
    public async Task<Result<IReadOnlyList<ShippingRegionOperatorResponse>>> Handle(
        ListShippingRegionOperatorsQuery request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        var regionId = new ShippingRegionId(request.RegionId);
        var sellerId = FinancialScope.TarheElahi;

        if (!await store.RegionExistsAsync(regionId, sellerId, ct))
        {
            return Result<IReadOnlyList<ShippingRegionOperatorResponse>>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        var operators = await store.ListOperatorsAsync(regionId, sellerId, ct);
        return Result<IReadOnlyList<ShippingRegionOperatorResponse>>.Success(operators);
    }
}
