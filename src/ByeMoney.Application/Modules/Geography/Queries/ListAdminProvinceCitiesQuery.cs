using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Geography.Queries;

public sealed record ListAdminProvinceCitiesQuery(Guid ProvinceId)
    : IRequest<Result<IReadOnlyList<GeographyCityDto>>>;

public sealed class ListAdminProvinceCitiesQueryValidator
    : AbstractValidator<ListAdminProvinceCitiesQuery>
{
    public ListAdminProvinceCitiesQueryValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.ProvinceId)
            .NotEmpty()
            .WithErrorCode(GeographyReadErrorCodes.InvalidProvinceId)
            .WithMessage(ApplicationErrors.Geography_InvalidProvinceId);
    }
}

public sealed class ListAdminProvinceCitiesQueryHandler(IGeographyStore geographyStore)
    : IRequestHandler<ListAdminProvinceCitiesQuery, Result<IReadOnlyList<GeographyCityDto>>>
{
    public async Task<Result<IReadOnlyList<GeographyCityDto>>> Handle(
        ListAdminProvinceCitiesQuery request,
        CancellationToken ct)
    {
        var provinceId = new ProvinceId(request.ProvinceId);
        var province = await geographyStore.GetProvinceByIdReadOnlyAsync(provinceId, ct);

        if (province is null)
        {
            return Result<IReadOnlyList<GeographyCityDto>>.NotFound(
                ApplicationErrors.Geography_ProvinceNotFound,
                GeographyReadErrorCodes.ProvinceNotFound);
        }

        var cities = await geographyStore.GetCitiesByProvinceIdReadOnlyAsync(provinceId, ct);

        var items = cities
            .OrderBy(c => c.PostexCode)
            .ThenBy(c => c.Id.Value)
            .Select(c => new GeographyCityDto(
                c.Id.Value,
                c.ProvinceId.Value,
                province.PostexCode,
                c.PostexCode,
                c.Name))
            .ToArray();

        return Result<IReadOnlyList<GeographyCityDto>>.Success(items);
    }
}
