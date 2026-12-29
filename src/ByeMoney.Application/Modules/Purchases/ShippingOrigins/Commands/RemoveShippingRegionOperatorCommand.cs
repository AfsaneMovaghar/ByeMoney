using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record RemoveShippingRegionOperatorCommand(Guid RegionId, Guid UserId)
    : IRequest<Result<bool>>;

public sealed class RemoveShippingRegionOperatorCommandValidator
    : AbstractValidator<RemoveShippingRegionOperatorCommand>
{
    public RemoveShippingRegionOperatorCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.RegionId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingRegionOperator_RegionIdRequired);

        RuleFor(x => x.UserId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingRegionOperator_UserIdRequired);
    }
}

public sealed class RemoveShippingRegionOperatorCommandHandler(
    IShippingRegionOperatorStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<RemoveShippingRegionOperatorCommand, Result<bool>>
{
    public async Task<Result<bool>> Handle(
        RemoveShippingRegionOperatorCommand request,
        CancellationToken ct)
    {
        if (regionAccess is not null)
        {
            await regionAccess.EnsureUnrestrictedAsync(ct);
        }

        var regionId = new ShippingRegionId(request.RegionId);
        var userId = new UserId(request.UserId);
        var sellerId = FinancialScope.TarheElahi;

        if (!await store.RegionExistsAsync(regionId, sellerId, ct))
        {
            return Result<bool>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        var assignment = await store.GetAssignmentAsync(regionId, userId, ct);
        if (assignment is null || !assignment.IsActive)
        {
            return Result<bool>.NotFound(
                ApplicationErrors.ShippingRegionOperator_NotFound,
                ShippingOriginErrorCodes.OperatorNotFound);
        }

        assignment.Revoke();
        await store.SaveChangesAsync(ct);
        return Result<bool>.Success(true);
    }
}
