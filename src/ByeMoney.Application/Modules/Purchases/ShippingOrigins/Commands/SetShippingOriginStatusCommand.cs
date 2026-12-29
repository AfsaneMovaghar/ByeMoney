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

public sealed record SetShippingOriginStatusCommand(
    string OriginId,
    bool IsActive)
    : IRequest<Result<AdminShippingOriginResponse>>;

public sealed class SetShippingOriginStatusCommandValidator : AbstractValidator<SetShippingOriginStatusCommand>
{
    public SetShippingOriginStatusCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.OriginId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId)
            .Must(id => ShippingSlugRule.IsValid(id?.Trim()))
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId);
    }
}

public sealed class SetShippingOriginStatusCommandHandler(
    IShippingOriginStore store,
    IGeographyStore geographyStore,
    IShippingRegionAccessService? regionAccess = null,
    ITarhElahiIntegrationClient? tarhElahiClient = null)
    : IRequestHandler<SetShippingOriginStatusCommand, Result<AdminShippingOriginResponse>>
{
    public async Task<Result<AdminShippingOriginResponse>> Handle(
        SetShippingOriginStatusCommand request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        var result = await store.ExecuteMutationAsync(() => HandleMutationAsync(request, ct), ct);
        return request.IsActive
            ? await ShippingOriginCatalogSync.AfterSaveAsync(result, tarhElahiClient, ct)
            : result;
    }

    private async Task<Result<AdminShippingOriginResponse>> HandleMutationAsync(
        SetShippingOriginStatusCommand request,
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

        var region = await store.GetRegionByIdAsync(origin.RegionId.Value, sellerId, ct);
        if (region is null)
        {
            return Result<AdminShippingOriginResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        if (request.IsActive)
        {
            if (!origin.HasSenderProfile)
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_SenderProfileRequired,
                    ShippingOriginErrorCodes.SenderProfileRequired);
            }

            if (ShippingSenderProfileInspector.IsSampleProfile(origin.SenderProfile))
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_SenderSampleProfile,
                    ShippingOriginErrorCodes.SenderSampleProfile);
            }

            if (!region.IsActive)
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_RegionInactive,
                    ShippingOriginErrorCodes.RegionInactive);
            }

            origin.Activate(region);
        }
        else
        {
            origin.Deactivate();
        }

        await store.SaveChangesAsync(ct);
        var originIdsWithSettings = await store.GetOriginIdsWithSettingsAsync([origin.Id], ct);
        var (city, province) = await ShippingOriginGeographyResolver.LoadForOriginAsync(geographyStore, origin, ct);

        return Result<AdminShippingOriginResponse>.Success(
            ShippingOriginMapper.ToAdminOriginResponse(
                origin,
                region,
                originIdsWithSettings.Contains(origin.Id),
                city,
                province));
    }
}
