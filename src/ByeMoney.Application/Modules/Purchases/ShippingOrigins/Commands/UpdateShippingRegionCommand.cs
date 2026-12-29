using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record UpdateShippingRegionCommand(
    Guid RegionId,
    string? DisplayName,
    bool? IsActive)
    : IRequest<Result<AdminShippingRegionResponse>>;

public sealed class UpdateShippingRegionCommandValidator : AbstractValidator<UpdateShippingRegionCommand>
{
    public UpdateShippingRegionCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.RegionId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_RegionIdRequired);

        RuleFor(x => x)
            .Must(x => x.DisplayName is not null || x.IsActive.HasValue)
            .WithMessage(ApplicationErrors.ShippingOrigin_NoUpdateFields);

        RuleFor(x => x.DisplayName)
            .Must(name => !string.IsNullOrWhiteSpace(name))
            .When(x => x.DisplayName is not null)
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameRequired)
            .Must(name => name!.Trim().Length <= ShippingRegion.DisplayNameMaxLength)
            .When(x => x.DisplayName is not null)
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameTooLong);
    }
}

public sealed class UpdateShippingRegionCommandHandler(
    IShippingOriginStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<UpdateShippingRegionCommand, Result<AdminShippingRegionResponse>>
{
    public async Task<Result<AdminShippingRegionResponse>> Handle(
        UpdateShippingRegionCommand request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        return await store.ExecuteMutationAsync(() => HandleMutationAsync(request, ct), ct);
    }

    private async Task<Result<AdminShippingRegionResponse>> HandleMutationAsync(
        UpdateShippingRegionCommand request,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        var regionId = new ShippingRegionId(request.RegionId);
        var region = await store.GetRegionByIdAsync(regionId, sellerId, ct);
        if (region is null)
        {
            return Result<AdminShippingRegionResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        if (request.IsActive == false && region.IsActive)
        {
            var activeOrigins = await store.CountActiveOriginsInRegionAsync(regionId, ct);
            if (activeOrigins > 0)
            {
                return Result<AdminShippingRegionResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_RegionHasActiveOrigins,
                    ShippingOriginErrorCodes.RegionHasActiveOrigins);
            }
        }

        if (request.DisplayName is not null)
        {
            region.UpdateDisplayName(request.DisplayName);
        }

        if (request.IsActive.HasValue)
        {
            if (request.IsActive.Value)
            {
                region.Activate();
            }
            else
            {
                region.Deactivate();
            }
        }

        await store.SaveChangesAsync(ct);

        var countsByRegion = await store.GetOriginCountsByRegionAsync(sellerId, ct);
        var counts = countsByRegion.TryGetValue(region.Id, out var c)
            ? c
            : new RegionOriginCounts(0, 0);

        return Result<AdminShippingRegionResponse>.Success(
            ShippingOriginMapper.ToAdminRegionResponse(region, counts));
    }
}
