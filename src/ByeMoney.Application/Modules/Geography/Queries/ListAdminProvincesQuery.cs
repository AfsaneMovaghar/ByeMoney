using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using MediatR;

namespace ByeMoney.Application.Modules.Geography.Queries;

public sealed record ListAdminProvincesQuery : IRequest<IReadOnlyList<GeographyProvinceDto>>;

public sealed class ListAdminProvincesQueryHandler(IGeographyStore geographyStore)
    : IRequestHandler<ListAdminProvincesQuery, IReadOnlyList<GeographyProvinceDto>>
{
    public async Task<IReadOnlyList<GeographyProvinceDto>> Handle(
        ListAdminProvincesQuery request,
        CancellationToken ct)
    {
        var provinces = await geographyStore.GetAllProvincesReadOnlyAsync(ct);

        return provinces
            .OrderBy(p => p.PostexCode)
            .ThenBy(p => p.Id.Value)
            .Select(p => new GeographyProvinceDto(p.Id.Value, p.PostexCode, p.Name))
            .ToArray();
    }
}
