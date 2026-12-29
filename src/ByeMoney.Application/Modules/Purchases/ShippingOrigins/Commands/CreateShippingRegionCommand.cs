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

public sealed record CreateShippingRegionCommand(
    string Code,
    string DisplayName,
    bool IsActive = false)
    : IRequest<Result<AdminShippingRegionResponse>>;

public sealed class CreateShippingRegionCommandValidator : AbstractValidator<CreateShippingRegionCommand>
{
    public CreateShippingRegionCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Code)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidRegionCode)
            .Must(code => ShippingSlugRule.IsValid(code?.Trim()))
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidRegionCode);

        RuleFor(x => x.DisplayName)
            .Must(name => !string.IsNullOrWhiteSpace(name))
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameRequired)
            .Must(name => name!.Trim().Length <= ShippingRegion.DisplayNameMaxLength)
            .WithMessage(ApplicationErrors.ShippingOrigin_DisplayNameTooLong);
    }
}

public sealed class CreateShippingRegionCommandHandler(
    IShippingOriginStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<CreateShippingRegionCommand, Result<AdminShippingRegionResponse>>
{
    public async Task<Result<AdminShippingRegionResponse>> Handle(
        CreateShippingRegionCommand request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        return await store.ExecuteMutationAsync(() => HandleMutationAsync(request, ct), ct);
    }

    private async Task<Result<AdminShippingRegionResponse>> HandleMutationAsync(
        CreateShippingRegionCommand request,
        CancellationToken ct)
    {
        var sellerId = FinancialScope.TarheElahi;
        var code = request.Code.Trim();

        var existing = await store.GetRegionByCodeAsync(code, sellerId, ct);
        if (existing is not null)
        {
            return Result<AdminShippingRegionResponse>.Conflict(
                ApplicationErrors.ShippingOrigin_RegionAlreadyExists,
                ShippingOriginErrorCodes.RegionAlreadyExists);
        }

        var region = ShippingRegion.Create(
            id: ShippingRegionId.New(),
            sellerId: sellerId,
            code: code,
            displayName: request.DisplayName,
            isActive: request.IsActive);

        store.AddRegion(region);
        var saveResult = await store.SaveChangesAsync(ct);
        if (saveResult == ShippingOriginSaveResult.DuplicateRegionCode)
        {
            return Result<AdminShippingRegionResponse>.Conflict(
                ApplicationErrors.ShippingOrigin_RegionAlreadyExists,
                ShippingOriginErrorCodes.RegionAlreadyExists);
        }

        return Result<AdminShippingRegionResponse>.Success(
            ShippingOriginMapper.ToAdminRegionResponse(region, new RegionOriginCounts(0, 0)));
    }
}
