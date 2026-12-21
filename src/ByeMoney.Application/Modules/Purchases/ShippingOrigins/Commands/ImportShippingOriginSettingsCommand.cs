using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record ImportShippingOriginSettingsCommand(
    bool DryRun,
    LegacyStrapiShippingSettingSource Source,
    IReadOnlyList<string>? OriginIds = null)
    : IRequest<Result<ImportShippingOriginSettingsReport>>;

public sealed class ImportShippingOriginSettingsCommandValidator
    : AbstractValidator<ImportShippingOriginSettingsCommand>
{
    public ImportShippingOriginSettingsCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Source)
            .NotNull()
            .WithMessage(ApplicationErrors.ShippingOriginSetting_ImportSourceRequired);

        When(x => x.OriginIds is not null, () =>
        {
            RuleForEach(x => x.OriginIds!)
                .NotNull()
                .WithMessage(ApplicationErrors.ShippingOriginSetting_ImportNullOriginId);
        });
    }
}

public sealed class ImportShippingOriginSettingsCommandHandler(
    ShippingOriginSettingImportService importService)
    : IRequestHandler<ImportShippingOriginSettingsCommand, Result<ImportShippingOriginSettingsReport>>
{
    public Task<Result<ImportShippingOriginSettingsReport>> Handle(
        ImportShippingOriginSettingsCommand request,
        CancellationToken ct) =>
        importService.ImportAsync(
            dryRun: request.DryRun,
            source: request.Source,
            originIds: request.OriginIds,
            ct: ct);
}
