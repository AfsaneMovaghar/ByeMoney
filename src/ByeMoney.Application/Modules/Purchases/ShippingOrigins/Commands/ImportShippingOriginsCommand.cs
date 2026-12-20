using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record ImportShippingOriginsCommand(
    bool DryRun,
    IReadOnlyList<ImportShippingOriginSourceItem> Origins,
    IReadOnlyList<ImportOriginRegionMapping>? RegionMappings = null,
    bool UseConfiguredPostexSenders = true)
    : IRequest<Result<ImportShippingOriginsReport>>;

public sealed class ImportShippingOriginsCommandValidator : AbstractValidator<ImportShippingOriginsCommand>
{
    public ImportShippingOriginsCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.Origins)
            .NotNull()
            .WithMessage(ApplicationErrors.ShippingOrigin_ImportSourcesRequired)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_ImportSourcesRequired);

        RuleForEach(x => x.Origins)
            .NotNull()
            .WithMessage(ApplicationErrors.ShippingOrigin_ImportNullItem);

        When(x => x.RegionMappings is not null, () =>
        {
            RuleForEach(x => x.RegionMappings!)
                .NotNull()
                .WithMessage(ApplicationErrors.ShippingOrigin_ImportNullItem);
        });
    }
}

public sealed class ImportShippingOriginsCommandHandler(ShippingOriginImportService importService)
    : IRequestHandler<ImportShippingOriginsCommand, Result<ImportShippingOriginsReport>>
{
    public Task<Result<ImportShippingOriginsReport>> Handle(
        ImportShippingOriginsCommand request,
        CancellationToken ct) =>
        importService.ImportAsync(
            dryRun: request.DryRun,
            sourceItems: request.Origins,
            regionMappings: request.RegionMappings,
            useConfiguredPostexSenders: request.UseConfiguredPostexSenders,
            ct: ct);
}
