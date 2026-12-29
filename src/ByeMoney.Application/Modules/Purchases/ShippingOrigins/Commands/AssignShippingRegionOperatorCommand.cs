using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;

public sealed record AssignShippingRegionOperatorCommand(Guid RegionId, Guid UserId)
    : IRequest<Result<ShippingRegionOperatorResponse>>;

public sealed class AssignShippingRegionOperatorCommandValidator
    : AbstractValidator<AssignShippingRegionOperatorCommand>
{
    public AssignShippingRegionOperatorCommandValidator()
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

public sealed class AssignShippingRegionOperatorCommandHandler(
    IShippingRegionOperatorStore store,
    IShippingRegionAccessService? regionAccess = null)
    : IRequestHandler<AssignShippingRegionOperatorCommand, Result<ShippingRegionOperatorResponse>>
{
    public async Task<Result<ShippingRegionOperatorResponse>> Handle(
        AssignShippingRegionOperatorCommand request,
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
            return Result<ShippingRegionOperatorResponse>.NotFound(
                ApplicationErrors.ShippingOrigin_RegionNotFound,
                ShippingOriginErrorCodes.RegionNotFound);
        }

        var user = await store.GetUserAsync(userId, ct);
        if (user is null)
        {
            return Result<ShippingRegionOperatorResponse>.NotFound(
                ApplicationErrors.ShippingRegionOperator_UserNotFound,
                ShippingOriginErrorCodes.OperatorUserNotFound);
        }

        var assignment = await store.GetAssignmentAsync(regionId, userId, ct);
        if (assignment is { IsActive: true })
        {
            return Result<ShippingRegionOperatorResponse>.Conflict(
                ApplicationErrors.ShippingRegionOperator_AlreadyAssigned,
                ShippingOriginErrorCodes.OperatorAlreadyAssigned);
        }

        var now = DateTime.UtcNow;
        if (assignment is null)
        {
            assignment = ShippingRegionOperator.Create(regionId, userId, sellerId, now);
            store.Add(assignment);
        }
        else
        {
            assignment.Reactivate(now);
        }

        var saveResult = await store.SaveChangesAsync(ct);
        if (saveResult == ShippingRegionOperatorSaveResult.DuplicateAssignment)
        {
            return Result<ShippingRegionOperatorResponse>.Conflict(
                ApplicationErrors.ShippingRegionOperator_AlreadyAssigned,
                ShippingOriginErrorCodes.OperatorAlreadyAssigned);
        }

        var displayName = string.IsNullOrWhiteSpace(user.DisplayName) ? null : user.DisplayName.Trim();
        return Result<ShippingRegionOperatorResponse>.Success(new ShippingRegionOperatorResponse(
            regionId.Value,
            user.Id.Value,
            user.ExternalUserId,
            displayName,
            user.Phone,
            user.IsActive,
            assignment.AssignedAtUtc));
    }
}
