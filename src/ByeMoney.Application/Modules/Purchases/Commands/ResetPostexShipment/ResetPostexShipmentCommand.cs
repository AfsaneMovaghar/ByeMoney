using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using FluentValidation;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Commands.ResetPostexShipment;

public sealed record ResetPostexShipmentCommand(Guid CartId, string ParcelId, string Reason, bool NeverHandedOver,
    string? CancellationRequestNumber = null) : IRequest;

public sealed class ResetPostexShipmentCommandValidator : AbstractValidator<ResetPostexShipmentCommand>
{
    public ResetPostexShipmentCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.CartId).NotEmpty().WithMessage(OrderErrors.InvalidCartId);
        RuleFor(x => x.ParcelId).NotEmpty().MaximumLength(PhysicalProductPurchase.ProviderParcelIdMaxLength)
            .WithMessage(OrderErrors.InvalidProviderParcelId);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000).WithMessage(OrderErrors.CarrierReturn_NoteRequired);
        RuleFor(x => x.NeverHandedOver).Equal(true).WithMessage(OrderErrors.PostexShipmentResetNotAllowed);
        RuleFor(x => x.CancellationRequestNumber).MaximumLength(200)
            .WithMessage(OrderErrors.PostexShipmentResetNotAllowed);
    }
}

public sealed class ResetPostexShipmentCommandHandler(
    IPhysicalDeliveryStore store,
    IEnumerable<IShipmentProviderClient> shipmentClients,
    IEnumerable<ITrackingProviderClient> trackingClients,
    ICurrentUserService currentUser,
    IShippingRegionAccessService regionAccess,
    IUnitOfWork unitOfWork) : IRequestHandler<ResetPostexShipmentCommand>
{
    public async Task Handle(ResetPostexShipmentCommand request, CancellationToken ct)
    {
        var actor = currentUser.UserId
            ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);
        var owner = await store.FindCartOwnerAsync(request.CartId, ct)
            ?? throw new NotFoundException(OrderErrors.CartNotFound);
        await regionAccess.EnsureCanAccessRegionAsync(await store.GetCartShippingRegionIdAsync(request.CartId, ct), ct);

        var requestNumber = request.CancellationRequestNumber?.Trim();
        var (parcel, result) = await PostexCancellationProof.ReadAsync(
            shipmentClients, trackingClients, request.CartId, request.ParcelId, ct);
        if (result.Outcome == TrackingOutcome.Returned &&
            result.StatusCode == PhysicalProductPurchase.CancellationRequestedStatusCode &&
            result.ParentCode == PhysicalProductPurchase.CanceledParentCode && string.IsNullOrWhiteSpace(requestNumber))
        {
            throw new ConflictDomainException(OrderErrors.PostexShipmentCancellationRequestRequired);
        }
        var confirmed = result.StatusCode == PhysicalProductPurchase.CancelledDispatchStatusCode;
        var pending = result.StatusCode == PhysicalProductPurchase.CancellationRequestedStatusCode &&
            !string.IsNullOrWhiteSpace(requestNumber);
        if (result.Outcome != TrackingOutcome.Returned || result.StatusCode is not int observedStatus ||
            (!confirmed && !pending) || !request.NeverHandedOver ||
            result.ParentCode != PhysicalProductPurchase.CanceledParentCode)
        {
            throw new ConflictDomainException(OrderErrors.PostexShipmentCancellationUnconfirmed);
        }

        await store.ExecuteLockedAsync(owner.BuyerId, request.CartId, async () =>
        {
            var cart = await store.GetCartForUpdateAsync(request.CartId, ct)
                ?? throw new NotFoundException(OrderErrors.CartNotFound);
            if (cart.CancelledPostexShipment?.ParcelId == request.ParcelId)
            {
                return true;
            }

            var purchases = await store.GetPurchasesAsync(request.CartId, ct);
            var active = purchases.Where(p => p.RemainingQuantity > 0).ToArray();
            if (cart.Status != CartStatus.Paid || cart.CancelledPostexShipment is not null ||
                active.Length == 0 || active.Any(p => !p.CanResetCancelledPostexShipment(request.ParcelId) ||
                    (p.CancelledQuantity > 0 && p.CarrierParcelQuantity != p.RemainingQuantity)) ||
                purchases.Any(p => p.RemainingQuantity == 0 && p.HasCarrierParcel) ||
                await store.HasSettledOrderAsync(request.CartId, purchases.Select(p => p.Id.Value).ToArray(), ct) ||
                await store.IsProviderParcelAssignedToAnotherCartAsync(
                    PhysicalProductPurchase.PostexProvider, request.ParcelId, request.CartId, ct))
            {
                throw new ConflictDomainException(OrderErrors.PostexShipmentResetNotAllowed);
            }

            var items = active.Select(p => p.ResetCancelledPostexShipment(request.ParcelId)).ToArray();
            cart.ArchiveCancelledPostexShipment(new CancelledPostexShipment(
                request.ParcelId, observedStatus, result.ParentCode.Value, DateTime.UtcNow, actor,
                request.Reason.Trim(), parcel.ActualCarrierCostIrr, parcel.ActualCarrierCostCurrency,
                parcel.ActualCarrierCostIrr.HasValue ? DateTime.UtcNow : null, items,
                CancellationRequestNumber: string.IsNullOrWhiteSpace(requestNumber) ? null : requestNumber));
            cart.MarkLastEditedByAdmin(actor, DateTime.UtcNow);
            await unitOfWork.SaveChangesAsync(ct);
            return true;
        }, ct);
    }
}

internal static class PostexCancellationProof
{
    public static async Task<(ShipmentCreateResult Parcel, TrackingResult Tracking)> ReadAsync(
        IEnumerable<IShipmentProviderClient> shipmentClients, IEnumerable<ITrackingProviderClient> trackingClients,
        Guid cartId, string parcelId, CancellationToken ct)
    {
        var shipment = shipmentClients.SingleOrDefault(c => c.Provider == PhysicalProductPurchase.PostexProvider && c.IsConfigured);
        var tracking = trackingClients.SingleOrDefault(c => c.Provider == PhysicalProductPurchase.PostexProvider && c.IsConfigured);
        if (shipment is null || tracking is null)
        {
            throw new ConflictDomainException(OrderErrors.PostexShipmentCancellationUnconfirmed);
        }

        // انتساب مرسوله با کلید منحصربه‌فرد سبد و سپس وضعیت همان ارجاع احراز می‌شود.
        var orderNo = $"BM-{cartId:N}";
        var parcel = await shipment.GetParcelAsync(orderNo, ct);
        if (parcel.Outcome is not (ShipmentCreateOutcome.AlreadyExists or ShipmentCreateOutcome.Created) ||
            parcel.ProviderParcelId != parcelId || parcel.CustomOrderNo != orderNo)
        {
            throw new ConflictDomainException(OrderErrors.PostexShipmentCancellationUnconfirmed);
        }

        return (parcel, await tracking.GetTrackingAsync(new TrackingLookup(parcelId, null), ct));
    }
}

public sealed record ConfirmPostexCancellationCommand(Guid CartId, string ParcelId) : IRequest;

public sealed class ConfirmPostexCancellationCommandValidator : AbstractValidator<ConfirmPostexCancellationCommand>
{
    public ConfirmPostexCancellationCommandValidator()
    {
        RuleFor(x => x.CartId).NotEmpty().WithMessage(OrderErrors.InvalidCartId);
        RuleFor(x => x.ParcelId).NotEmpty().MaximumLength(PhysicalProductPurchase.ProviderParcelIdMaxLength)
            .WithMessage(OrderErrors.InvalidProviderParcelId);
    }
}

public sealed class ConfirmPostexCancellationCommandHandler(
    IPhysicalDeliveryStore store, IEnumerable<IShipmentProviderClient> shipmentClients,
    IEnumerable<ITrackingProviderClient> trackingClients, ICurrentUserService currentUser,
    IShippingRegionAccessService regionAccess, IUnitOfWork unitOfWork) : IRequestHandler<ConfirmPostexCancellationCommand>
{
    public async Task Handle(ConfirmPostexCancellationCommand request, CancellationToken ct)
    {
        var actor = currentUser.UserId
            ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);
        var owner = await store.FindCartOwnerAsync(request.CartId, ct)
            ?? throw new NotFoundException(OrderErrors.CartNotFound);
        await regionAccess.EnsureCanAccessRegionAsync(await store.GetCartShippingRegionIdAsync(request.CartId, ct), ct);
        var (_, result) = await PostexCancellationProof.ReadAsync(
            shipmentClients, trackingClients, request.CartId, request.ParcelId, ct);
        if (result.Outcome != TrackingOutcome.Returned ||
            result.StatusCode != PhysicalProductPurchase.CancelledDispatchStatusCode ||
            result.ParentCode != PhysicalProductPurchase.CanceledParentCode)
        {
            throw new ConflictDomainException(OrderErrors.PostexShipmentCancellationUnconfirmed);
        }

        await store.ExecuteLockedAsync(owner.BuyerId, request.CartId, async () =>
        {
            var cart = await store.GetCartForUpdateAsync(request.CartId, ct)
                ?? throw new NotFoundException(OrderErrors.CartNotFound);
            if (cart.CancelledPostexShipment?.ParcelId != request.ParcelId)
            {
                throw new ConflictDomainException(OrderErrors.PostexShipmentResetNotAllowed);
            }

            if (!cart.CancelledPostexShipment.IsCancellationConfirmed)
            {
                var now = DateTime.UtcNow;
                cart.ConfirmPostexCancellation(actor, now);
                cart.MarkLastEditedByAdmin(actor, now);
                await unitOfWork.SaveChangesAsync(ct);
            }
            return true;
        }, ct);
    }
}

public sealed record ConfirmPostexRefundCommand(Guid CartId, string Evidence) : IRequest;

public sealed class ConfirmPostexRefundCommandValidator : AbstractValidator<ConfirmPostexRefundCommand>
{
    public ConfirmPostexRefundCommandValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.CartId).NotEmpty().WithMessage(OrderErrors.InvalidCartId);
        RuleFor(x => x.Evidence).NotEmpty().MaximumLength(1000).WithMessage(OrderErrors.CarrierReturn_NoteRequired);
    }
}

public sealed class ConfirmPostexRefundCommandHandler(
    IPhysicalDeliveryStore store, ICurrentUserService currentUser,
    IShippingRegionAccessService regionAccess, IUnitOfWork unitOfWork) : IRequestHandler<ConfirmPostexRefundCommand>
{
    public async Task Handle(ConfirmPostexRefundCommand request, CancellationToken ct)
    {
        var actor = currentUser.UserId
            ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);
        var owner = await store.FindCartOwnerAsync(request.CartId, ct)
            ?? throw new NotFoundException(OrderErrors.CartNotFound);
        await regionAccess.EnsureCanAccessRegionAsync(await store.GetCartShippingRegionIdAsync(request.CartId, ct), ct);
        await store.ExecuteLockedAsync(owner.BuyerId, request.CartId, async () =>
        {
            var cart = await store.GetCartForUpdateAsync(request.CartId, ct)
                ?? throw new NotFoundException(OrderErrors.CartNotFound);
            if (cart.CancelledPostexShipment is not { IsCancellationConfirmed: true })
            {
                throw new ConflictDomainException(OrderErrors.PostexShipmentResetNotAllowed);
            }

            if (cart.CancelledPostexShipment.RefundConfirmedAtUtc is null)
            {
                var now = DateTime.UtcNow;
                cart.ConfirmCancelledPostexRefund(actor, request.Evidence.Trim(), now);
                cart.MarkLastEditedByAdmin(actor, now);
                await unitOfWork.SaveChangesAsync(ct);
            }
            return true;
        }, ct);
    }
}
