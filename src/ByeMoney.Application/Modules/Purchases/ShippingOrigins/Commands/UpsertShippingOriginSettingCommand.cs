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

public sealed record UpsertShippingOriginSettingCommand(
    string OriginId,
    string? CostMode,
    decimal? FixedAmountInNoor,
    decimal? FreeShippingThresholdInNoor,
    string? PackagingMode,
    decimal? PackagingAmountInNoor,
    string? CollectionType,
    string? CourierCode,
    string? ServiceType)
    : IRequest<Result<AdminShippingOriginSettingResponse>>;

public sealed class UpsertShippingOriginSettingCommandValidator
    : AbstractValidator<UpsertShippingOriginSettingCommand>
{
    public UpsertShippingOriginSettingCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.OriginId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId)
            .Must(id => ShippingSlugRule.IsValid(id?.Trim()))
            .WithMessage(ApplicationErrors.ShippingOrigin_InvalidOriginId);

        RuleFor(x => x.CostMode)
            .Must(mode => !string.IsNullOrWhiteSpace(mode))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_CostModeRequired)
            .Must(mode => ShippingOriginSettingParser.TryParseCanonicalCostMode(mode, out _))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidCostMode);

        RuleFor(x => x.FixedAmountInNoor)
            .Must(amount => !amount.HasValue || ShippingOriginSettingParser.IsValidWholeNoorAmount(amount.Value))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidFixedAmount);

        RuleFor(x => x.FixedAmountInNoor)
            .NotNull()
            .When(x => ShippingOriginSettingParser.TryParseCanonicalCostMode(x.CostMode, out var mode)
                       && mode == ShippingCostMode.Fixed)
            .WithMessage(ApplicationErrors.ShippingOriginSetting_FixedAmountRequired);

        RuleFor(x => x.FreeShippingThresholdInNoor)
            .Must(amount => !amount.HasValue || ShippingOriginSettingParser.IsValidWholeNoorAmount(amount.Value))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidFreeThreshold);

        RuleFor(x => x.PackagingMode)
            .Must(mode => !string.IsNullOrWhiteSpace(mode))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_PackagingModeRequired)
            .Must(mode => ShippingOriginSettingParser.TryParseCanonicalPackagingMode(mode, out _))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidPackagingMode);

        RuleFor(x => x.PackagingAmountInNoor)
            .NotNull()
            .WithMessage(ApplicationErrors.ShippingOriginSetting_PackagingAmountRequired)
            .Must(amount => ShippingOriginSettingParser.IsValidWholeNoorAmount(amount!.Value))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidPackagingAmount);

        RuleFor(x => x.CollectionType)
            .Must(type => !string.IsNullOrWhiteSpace(type))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_CollectionTypeRequired)
            .Must(type => ShippingOriginSettingParser.TryParseCanonicalCollectionType(type, out _))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidCollectionType);

        RuleFor(x => x.CourierCode)
            .Must(code => !string.IsNullOrWhiteSpace(code))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_CourierCodeRequired)
            .Must(code => ShippingDispatchCodeRule.TryNormalize(code, out _))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidCourierCode);

        RuleFor(x => x.ServiceType)
            .Must(code => !string.IsNullOrWhiteSpace(code))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_ServiceTypeRequired)
            .Must(code => ShippingDispatchCodeRule.TryNormalize(code, out _))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_InvalidServiceType);

        RuleFor(x => x)
            .Must(x => !ShippingDispatchCodeRule.TryNormalize(x.CourierCode, out var courier)
                       || !ShippingDispatchCodeRule.TryNormalize(x.ServiceType, out var service)
                       || ShippingDispatchCodeRule.IsCourierServiceCompatible(courier, service))
            .WithMessage(ApplicationErrors.ShippingOriginSetting_IncompatibleCourierService);
    }
}

public sealed class UpsertShippingOriginSettingCommandHandler(
    IShippingOriginStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<UpsertShippingOriginSettingCommand, Result<AdminShippingOriginSettingResponse>>
{
    public async Task<Result<AdminShippingOriginSettingResponse>> Handle(
        UpsertShippingOriginSettingCommand request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        return await store.ExecuteMutationAsync(() => HandleMutationAsync(request, ct), ct);
    }

    private async Task<Result<AdminShippingOriginSettingResponse>> HandleMutationAsync(
        UpsertShippingOriginSettingCommand request,
        CancellationToken ct)
    {
        var originId = request.OriginId.Trim();
        var origin = await store.GetOriginBySlugForSellerAsync(
            originId,
            FinancialScope.TarheElahi,
            ct);
        if (origin is null)
        {
            return Result<AdminShippingOriginSettingResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_NotFound,
                ShippingOriginErrorCodes.OriginNotFound);
        }

        if (!ShippingOriginSettingParser.TryParseCanonicalCostMode(request.CostMode, out var costMode))
        {
            return Result<AdminShippingOriginSettingResponse>.Failure(
                ApplicationErrors.ShippingOriginSetting_InvalidCostMode);
        }

        if (!ShippingOriginSettingParser.TryParseCanonicalPackagingMode(request.PackagingMode, out var packagingMode))
        {
            return Result<AdminShippingOriginSettingResponse>.Failure(
                ApplicationErrors.ShippingOriginSetting_InvalidPackagingMode);
        }

        if (!ShippingOriginSettingParser.TryParseCanonicalCollectionType(request.CollectionType, out var collectionType))
        {
            return Result<AdminShippingOriginSettingResponse>.Failure(
                ApplicationErrors.ShippingOriginSetting_InvalidCollectionType);
        }

        if (!request.PackagingAmountInNoor.HasValue)
        {
            return Result<AdminShippingOriginSettingResponse>.Failure(
                ApplicationErrors.ShippingOriginSetting_PackagingAmountRequired);
        }

        var existing = await store.GetOriginSettingAsync(origin.Id, ct);
        ShippingOriginSetting setting;

        if (existing is null)
        {
            setting = ShippingOriginSetting.Create(
                shippingOriginId: origin.Id,
                costMode: costMode,
                fixedAmountInNoor: request.FixedAmountInNoor,
                packagingMode: packagingMode,
                collectionType: collectionType,
                courierCode: request.CourierCode!,
                serviceType: request.ServiceType!,
                freeShippingThresholdInNoor: request.FreeShippingThresholdInNoor,
                packagingAmountInNoor: request.PackagingAmountInNoor.Value);

            store.AddOriginSetting(setting);
        }
        else
        {
            existing.Update(
                costMode: costMode,
                fixedAmountInNoor: request.FixedAmountInNoor,
                freeShippingThresholdInNoor: request.FreeShippingThresholdInNoor,
                packagingMode: packagingMode,
                packagingAmountInNoor: request.PackagingAmountInNoor.Value,
                collectionType: collectionType,
                courierCode: request.CourierCode!,
                serviceType: request.ServiceType!);

            setting = existing;
        }

        var saveResult = await store.SaveChangesAsync(ct);
        if (saveResult == ShippingOriginSaveResult.DuplicateOriginSetting)
        {
            return Result<AdminShippingOriginSettingResponse>.Conflict(
                ApplicationErrors.ShippingOrigin_ConcurrentChange,
                ShippingOriginErrorCodes.ConcurrentChange);
        }

        return Result<AdminShippingOriginSettingResponse>.Success(
            ShippingOriginMapper.ToAdminOriginSettingResponse(origin, setting));
    }
}
