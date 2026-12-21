using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Validators;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record CreateShippingOriginCommand(
    string OriginId,
    string DisplayName,
    Guid RegionId,
    ShippingSenderProfileDto? SenderProfile = null,
    bool IsActive = false)
    : IRequest<Result<AdminShippingOriginResponse>>;

public sealed class CreateShippingOriginCommandValidator : AbstractValidator<CreateShippingOriginCommand>
{
    public CreateShippingOriginCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.OriginId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId)
            .Must(id => ShippingSlugRule.IsValid(id?.Trim()))
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId);

        RuleFor(x => x.DisplayName)
            .Must(name => !string.IsNullOrWhiteSpace(name))
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameRequired)
            .Must(name => name!.Trim().Length <= ShippingOrigin.DisplayNameMaxLength)
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameTooLong);

        RuleFor(x => x.RegionId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_RegionIdRequired);

        When(x => x.SenderProfile is not null, () =>
        {
            RuleFor(x => x.SenderProfile!)
                .SetValidator(new ShippingSenderProfileDtoValidator());
        });
    }
}

public sealed class CreateShippingOriginCommandHandler(IShippingOriginStore store)
    : IRequestHandler<CreateShippingOriginCommand, Result<AdminShippingOriginResponse>>
{
    public Task<Result<AdminShippingOriginResponse>> Handle(
        CreateShippingOriginCommand request,
        CancellationToken ct) =>
        store.ExecuteMutationAsync(() => HandleMutationAsync(request, ct), ct);

    private async Task<Result<AdminShippingOriginResponse>> HandleMutationAsync(
        CreateShippingOriginCommand request,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        var originId = request.OriginId.Trim();

        var existing = await store.GetOriginBySlugAsync(originId, ct);
        if (existing is not null)
        {
            return Result<AdminShippingOriginResponse>.Conflict(
                ApplicationErrors.ShippingOrigin_AlreadyExists,
                ShippingOriginErrorCodes.OriginAlreadyExists);
        }

        var region = await store.GetRegionByIdAsync(new ShippingRegionId(request.RegionId), sellerId, ct);
        if (region is null)
        {
            return Result<AdminShippingOriginResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        var senderProfile = request.SenderProfile is null
            ? null
            : ShippingSenderProfileInspector.ToDomain(request.SenderProfile);

        if (request.IsActive)
        {
            if (senderProfile is null)
            {
                return Result<AdminShippingOriginResponse>.Conflict(
                    ApplicationErrors.ShippingOrigin_SenderProfileRequired,
                    ShippingOriginErrorCodes.SenderProfileRequired);
            }

            if (ShippingSenderProfileInspector.IsSampleProfile(senderProfile))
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
        }

        var origin = ShippingOrigin.Create(
            id: ShippingOriginId.New(),
            originId: originId,
            sellerId: sellerId,
            displayName: request.DisplayName,
            region: region,
            senderProfile: senderProfile,
            isActive: request.IsActive);

        store.AddOrigin(origin);
        var saveResult = await store.SaveChangesAsync(ct);
        if (saveResult == ShippingOriginSaveResult.DuplicateOriginId)
        {
            return Result<AdminShippingOriginResponse>.Conflict(
                ApplicationErrors.ShippingOrigin_AlreadyExists,
                ShippingOriginErrorCodes.OriginAlreadyExists);
        }

        return Result<AdminShippingOriginResponse>.Success(
            ShippingOriginMapper.ToAdminOriginResponse(origin, region, hasSettings: false));
    }
}
