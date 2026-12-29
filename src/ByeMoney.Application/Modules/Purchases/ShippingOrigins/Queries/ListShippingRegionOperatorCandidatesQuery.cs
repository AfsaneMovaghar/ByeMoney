using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;

public sealed record ListShippingRegionOperatorCandidatesQuery(string? Search = null)
    : IRequest<IReadOnlyList<ShippingRegionOperatorCandidateResponse>>;

public sealed class ListShippingRegionOperatorCandidatesQueryHandler(
    IShippingRegionOperatorStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<ListShippingRegionOperatorCandidatesQuery, IReadOnlyList<ShippingRegionOperatorCandidateResponse>>
{
    public async Task<IReadOnlyList<ShippingRegionOperatorCandidateResponse>> Handle(
        ListShippingRegionOperatorCandidatesQuery request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        return await store.ListCandidatesAsync(request.Search, ct);
    }
}
