using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Commands.RecordManualCarrierCost;

public sealed class RecordManualCarrierCostCommandHandler(
    IPhysicalDeliveryStore deliveryStore,
    IShippingRegionAccessService? regionAccess = null,
    ICurrentUserService? currentUser = null)
    : IRequestHandler<RecordManualCarrierCostCommand>
{
    private const decimal RialsPerToman = 10m;
    private const string RialCurrency = "IRR";

    public async Task Handle(RecordManualCarrierCostCommand request, CancellationToken ct)
    {
        var owner = await deliveryStore.FindCartOwnerAsync(request.CartId, ct)
            ?? throw new NotFoundException(OrderErrors.CartNotFound);

        if (regionAccess is not null)
        {
            var regionId = await deliveryStore.GetCartShippingRegionIdAsync(request.CartId, ct);
            await regionAccess.EnsureCanAccessRegionAsync(regionId, ct);
        }

        await deliveryStore.ExecuteLockedAsync(owner.BuyerId, owner.CartId, async () =>
        {
            var purchases = await deliveryStore.GetPurchasesAsync(owner.CartId, ct);
            var hasManualShipment = purchases.Any(purchase =>
                purchase.DeliveryStatus is PhysicalDeliveryStatus.Shipped or PhysicalDeliveryStatus.Delivered &&
                PhysicalProductPurchase.IsUsablePostalTrackingCode(purchase.TrackingCode));
            var hasProviderShipment = purchases.Any(purchase =>
                purchase.ProviderParcelId is not null ||
                (purchase.TrackingProvider is not null && purchase.TrackingProvider != PhysicalProductPurchase.ManualProvider));

            if (!hasManualShipment || hasProviderShipment)
            {
                throw new ConflictDomainException(OrderErrors.ManualCarrierCostNotAllowed);
            }

            var now = DateTime.UtcNow;
            await deliveryStore.RecordActualCarrierCostAsync(
                owner.CartId, request.ActualCarrierCostInToman * RialsPerToman, RialCurrency, now, ct);
            if (currentUser?.UserId is Guid adminId)
            {
                await deliveryStore.RecordLastEditedByAdminAsync(owner.CartId, adminId, now, ct);
            }
            return true;
        }, ct);
    }
}
