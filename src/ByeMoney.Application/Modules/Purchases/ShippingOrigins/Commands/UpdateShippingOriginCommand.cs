using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record UpdateShippingOriginCommand(
    string OriginId,
    string? DisplayName,
    Guid? RegionId)
    : IRequest<Result<AdminShippingOriginResponse>>;

public sealed class UpdateShippingOriginCommandValidator : AbstractValidator<UpdateShippingOriginCommand>
{
    public UpdateShippingOriginCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.OriginId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId)
            .Must(id => ShippingSlugRule.IsValid(id?.Trim()))
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId);

        RuleFor(x => x)
            .Must(x => x.DisplayName is not null || x.RegionId.HasValue)
            .WithMessage(ApplicationErrors.ShippingOrigin_NoUpdateFields);

        RuleFor(x => x.DisplayName)
            .Must(name => !string.IsNullOrWhiteSpace(name))
            .When(x => x.DisplayName is not null)
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameRequired)
            .Must(name => name!.Trim().Length <= ShippingOrigin.DisplayNameMaxLength)
            .When(x => x.DisplayName is not null)
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameTooLong);

        RuleFor(x => x.RegionId)
            .Must(id => id!.Value != Guid.Empty)
            .When(x => x.RegionId.HasValue)
            .WithMessage(ApplicationErrors.ShippingOrigin_RegionIdRequired);
    }
}

public sealed class UpdateShippingOriginCommandHandler(
    IShippingOriginStore store,
    IGeographyStore geographyStore,
    IShippingRegionAccessService? regionAccess = null,
    ITarhElahiIntegrationClient? tarhElahiClient = null)
    : IRequestHandler<UpdateShippingOriginCommand, Result<AdminShippingOriginResponse>>
{
    public async Task<Result<AdminShippingOriginResponse>> Handle(
        UpdateShippingOriginCommand request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        var result = await store.ExecuteMutationAsync(() => HandleMutationAsync(request, ct), ct);
        return await ShippingOriginCatalogSync.AfterSaveAsync(result, tarhElahiClient, ct);
    }

    private async Task<Result<AdminShippingOriginResponse>> HandleMutationAsync(
        UpdateShippingOriginCommand request,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        var originId = request.OriginId.Trim();

        var origin = await store.GetOriginBySlugForSellerAsync(originId, sellerId, ct);
        if (origin?.RegionId is null)
        {
            return Result<AdminShippingOriginResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        ShippingRegion? targetRegion;
        if (request.RegionId.HasValue)
        {
            targetRegion = await store.GetRegionByIdAsync(new ShippingRegionId(request.RegionId.Value), sellerId, ct);
            if (targetRegion is null)
            {
                return Result<AdminShippingOriginResponse>.NotFound(
                    ApplicationErrors.ShippingOrigin_RegionNotFound,
                    ShippingOriginErrorCodes.RegionNotFound);
            }

            if (origin.IsActive && !targetRegion.IsActive)
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_RegionInactive,
                    ShippingOriginErrorCodes.RegionInactive);
            }

            origin.AssignRegion(targetRegion);
        }
        else
        {
            targetRegion = await store.GetRegionByIdAsync(origin.RegionId.Value, sellerId, ct);
            if (targetRegion is null)
            {
                return Result<AdminShippingOriginResponse>.NotFound(
                    ApplicationErrors.ShippingOrigin_RegionNotFound,
                    ShippingOriginErrorCodes.RegionNotFound);
            }
        }

        if (request.DisplayName is not null)
        {
            origin.UpdateDisplayName(request.DisplayName);
        }

        await store.SaveChangesAsync(ct);
        var originIdsWithSettings = await store.GetOriginIdsWithSettingsAsync([origin.Id], ct);
        var (city, province) = await ShippingOriginGeographyResolver.LoadForOriginAsync(geographyStore, origin, ct);

        return Result<AdminShippingOriginResponse>.Success(
            ShippingOriginMapper.ToAdminOriginResponse(
                origin,
                targetRegion,
                originIdsWithSettings.Contains(origin.Id),
                city,
                province));
    }
}
