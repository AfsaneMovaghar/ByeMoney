using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Commands.UpdatePhysicalDeliveryStatus;

public sealed class UpdatePhysicalDeliveryStatusCommandHandler(
    IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId> repository,
    IPhysicalDeliveryStore deliveryStore,
    IUnitOfWork unitOfWork,
    IOrderNotificationPublisher? notificationPublisher = null,
    IShippingRegionAccessService? regionAccess = null,
    ICurrentUserService? currentUser = null) :
    IRequestHandler<UpdatePhysicalDeliveryStatusCommand, PhysicalDeliveryStatusResponse>
{
    public async Task<PhysicalDeliveryStatusResponse> Handle(
        UpdatePhysicalDeliveryStatusCommand request, CancellationToken ct)
    {
        var owner = await deliveryStore.FindOwnerAsync(request.PurchaseId, ct)
            ?? throw new NotFoundException(OrderErrors.PhysicalPurchaseNotFound);

        if (regionAccess is not null)
        {
            var regionId = await deliveryStore.GetCartShippingRegionIdAsync(owner.CartId, ct);
            await regionAccess.EnsureCanAccessRegionAsync(regionId, ct);
        }

        var wasShipped = false;
        var wasDelivered = false;
        var allActiveDelivered = false;
        string scopeId = string.Empty;

        // خواندن و ذخیره زیر قفل خریدار و سبد انجام می‌شود تا با لغو هم‌زمان ناسازگار نشود.
        var response = await deliveryStore.ExecuteLockedAsync(owner.BuyerId, owner.CartId, async () =>
        {
            var purchase = await repository.GetByIdAsync(new PhysicalProductPurchaseId(request.PurchaseId), ct)
                ?? throw new NotFoundException(OrderErrors.PhysicalPurchaseNotFound);

            wasShipped = purchase.DeliveryStatus == PhysicalDeliveryStatus.Shipped;
            wasDelivered = purchase.DeliveryStatus == PhysicalDeliveryStatus.Delivered;
            scopeId = purchase.ScopeId;

            if (request.Status == nameof(PhysicalDeliveryStatus.Shipped))
            {
                var provider = request.TrackingProvider;
                if ((await deliveryStore.GetCartForUpdateAsync(owner.CartId, ct))?.CancelledPostexShipment is not null)
                {
                    if (!string.IsNullOrWhiteSpace(provider) &&
                        !string.Equals(provider.Trim(), PhysicalProductPurchase.ManualProvider, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ConflictDomainException(OrderErrors.PostexShipmentResetNotAllowed);
                    }

                    provider = PhysicalProductPurchase.ManualProvider;
                }

                purchase.MarkShipped(request.TrackingCode, provider, request.ProviderParcelId);
            }
            else
            {
                if (purchase.HasClosedParcelRefund)
                {
                    purchase.MarkDelivered();
                }

                if (purchase.HasUnresolvedCarrierReturn || purchase.HasClosedWithoutSettlementReturn)
                {
                    throw new DomainException(OrderErrors.PhysicalPurchase_DeliveryBlockedByCarrierReturn);
                }

                purchase.MarkDelivered();
            }

            repository.Update(purchase);
            await unitOfWork.SaveChangesAsync(ct);

            if (currentUser?.UserId is Guid adminId)
            {
                await deliveryStore.RecordLastEditedByAdminAsync(owner.CartId, adminId, DateTime.UtcNow, ct);
            }

            if (!wasDelivered &&
                purchase.DeliveryStatus == PhysicalDeliveryStatus.Delivered &&
                notificationPublisher is not null)
            {
                var cartPurchases = await deliveryStore.GetPurchasesAsync(owner.CartId, ct);
                var activePurchases = cartPurchases.Where(p => p.RemainingQuantity > 0).ToList();
                allActiveDelivered = activePurchases.Count == 0 ||
                    activePurchases.All(p => p.Id == purchase.Id || p.DeliveryStatus == PhysicalDeliveryStatus.Delivered);
            }

            return new PhysicalDeliveryStatusResponse(
                purchase.Id.Value, purchase.DeliveryStatus.ToString(), purchase.ShippedAtUtc, purchase.DeliveredAtUtc,
                purchase.TrackingCode, purchase.TrackingProvider);
        }, ct);

        if (notificationPublisher is not null)
        {
            if (!wasShipped && response.DeliveryStatus == nameof(PhysicalDeliveryStatus.Shipped))
            {
                await notificationPublisher.NotifyOrderShippedAsync(
                    owner.BuyerId, scopeId, owner.CartId, response.TrackingCode, ct);
            }
            else if (!wasDelivered && allActiveDelivered && response.DeliveryStatus == nameof(PhysicalDeliveryStatus.Delivered))
            {
                await notificationPublisher.NotifyOrderDeliveredAsync(
                    owner.BuyerId, scopeId, owner.CartId, ct);
            }
        }

        return response;
    }
}
