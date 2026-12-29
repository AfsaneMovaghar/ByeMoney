using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Validators;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record UpdateShippingOriginSenderProfileCommand(
    string OriginId,
    UpsertShippingSenderProfileDto? SenderProfile)
    : IRequest<Result<AdminShippingOriginResponse>>;

public sealed class UpdateShippingOriginSenderProfileCommandValidator
    : AbstractValidator<UpdateShippingOriginSenderProfileCommand>
{
    public UpdateShippingOriginSenderProfileCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.OriginId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId)
            .Must(id => ShippingSlugRule.IsValid(id?.Trim()))
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId);

        When(x => x.SenderProfile is not null, () =>
        {
            RuleFor(x => x.SenderProfile!)
                .SetValidator(new UpsertShippingSenderProfileDtoValidator());
        });
    }
}

public sealed class UpdateShippingOriginSenderProfileCommandHandler(
    IShippingOriginStore store,
    IGeographyStore geographyStore,
    IShippingRegionAccessService? regionAccess = null,
    ITarhElahiIntegrationClient? tarhElahiClient = null)
    : IRequestHandler<UpdateShippingOriginSenderProfileCommand, Result<AdminShippingOriginResponse>>
{
    public async Task<Result<AdminShippingOriginResponse>> Handle(
        UpdateShippingOriginSenderProfileCommand request,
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
        UpdateShippingOriginSenderProfileCommand request,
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

        City? city = null;
        Province? province = null;

        if (request.SenderProfile is null)
        {
            if (origin.IsActive)
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_ActiveRequiresSenderProfile,
                    ShippingOriginErrorCodes.ActiveRequiresSenderProfile);
            }

            origin.UpdateSenderProfile(null);
        }
        else
        {
            var resolvedGeo = await ShippingOriginGeographyResolver.ResolveForSelectionAsync(
                geographyStore,
                request.SenderProfile.ProvinceId,
                request.SenderProfile.InternalCityId,
                ct);

            if (!resolvedGeo.IsSuccess)
            {
                return resolvedGeo.Status == ResultStatus.NotFound
                    ? Result<AdminShippingOriginResponse>.NotFound(resolvedGeo.ErrorMessage!, resolvedGeo.ErrorCode)
                    : Result<AdminShippingOriginResponse>.Failure(resolvedGeo.ErrorMessage!, resolvedGeo.ErrorCode);
            }

            city = resolvedGeo.Value!.City;
            province = resolvedGeo.Value.Province;

            var profile = ShippingSenderProfileInspector.ToDomain(request.SenderProfile, city);
            if (origin.IsActive && ShippingSenderProfileInspector.IsSampleProfile(profile))
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_SenderSampleProfile,
                    ShippingOriginErrorCodes.SenderSampleProfile);
            }

            origin.UpdateSenderProfile(profile);
        }

        await store.SaveChangesAsync(ct);
        var originIdsWithSettings = await store.GetOriginIdsWithSettingsAsync([origin.Id], ct);

        return Result<AdminShippingOriginResponse>.Success(
            ShippingOriginMapper.ToAdminOriginResponse(
                origin,
                region,
                originIdsWithSettings.Contains(origin.Id),
                city,
                province));
    }
}
