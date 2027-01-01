using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Commands.CreatePhysicalShipment;
using ByeMoney.Application.Modules.Purchases.Orders.Constants;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Queries.GetAdminOrder;

public sealed class GetAdminOrderQueryHandler(
    IOrderReader reader,
    ICurrentUserService currentUser,
    IShippingRegionAccessService? regionAccess = null) :
    IRequestHandler<GetAdminOrderQuery, AdminOrderDetails>
{
    public async Task<AdminOrderDetails> Handle(GetAdminOrderQuery request, CancellationToken ct)
    {
        _ = currentUser.UserId
            ?? throw new UnauthorizedAccessException(ApplicationErrors.Wallet_UserNotAuthenticated);

        var snapshot = await reader.ReadAsync(null, null, FinancialScope.TarheElahi, ct);
        var row = OrderMapping.Build(snapshot, includeAdminResolutionDetails: true)
            .SingleOrDefault(item => item.Details.OrderId == request.OrderId)
            ?? throw new NotFoundException(OrderErrors.NotFound);
        if (regionAccess is not null)
        {
            await regionAccess.EnsureCanAccessRegionAsync(
                ShippingRegionAccessHelper.GetOrderRegionId(snapshot, row.Details),
                ct);
        }
        var buyer = snapshot.Buyers.Single(item => item.Id == row.BuyerId);
        var cart = OrderShippingAddressFinder.FindCart(snapshot, row.Details);

        // فراخوانی ادمین همهٔ کاربران را در تصویر می‌خواند، پس ادمین ثبت‌کننده هم در همین فهرست هست.
        var createdByAdmin = cart?.CreatedByAdminUserId is Guid adminUserId
            ? snapshot.Buyers.SingleOrDefault(item => item.Id == adminUserId)?.ExternalUserId
            : null;
        var lastEditedByAdmin = cart?.LastEditedByAdminUserId is Guid lastEditedAdminId
            ? snapshot.Buyers.SingleOrDefault(item => item.Id == lastEditedAdminId)?.ExternalUserId
            : null;

        AdminOrderPaymentBreakdown? paymentBreakdown = null;
        var breakdownRefIds = OrderMapping.GetPaymentBreakdownReferenceIds(snapshot, row.BuyerId, row.Details);
        if (breakdownRefIds.Count > 0)
        {
            var purchaseDebits = await reader.ReadPurchaseLedgerDebitsAsync(
                FinancialScope.TarheElahi, row.BuyerId, breakdownRefIds, ct);
            paymentBreakdown = OrderMapping.BuildPaymentBreakdown(
                snapshot, row.BuyerId, row.Details, purchaseDebits ?? []);
        }

        return new AdminOrderDetails(
            buyer.ExternalUserId,
            string.IsNullOrWhiteSpace(buyer.DisplayName) ? null : buyer.DisplayName,
            row.Details,
            MapShippingAddress(cart),
            createdByAdmin,
            cart?.AdminFreeReason,
            MapShippingOrigin(cart),
            cart?.ActualCarrierCostIrr,
            row.GatewayTopUps?.Select(t => new AdminOrderGatewayTopUp(t.Id.Value, t.ClientReferenceCode,
                t.BankReferenceNumber, t.Status.ToString(), t.AmountNoor, t.CreatedAtUtc,
                t.ConfirmedAtUtc, t.GatewayResultKind, t.ReviewReasonCode, t.CheckoutBatchId.HasValue)).ToArray(),
            paymentBreakdown, cart?.CancelledPostexShipment, lastEditedByAdmin,
            MapParcelSuggestion(cart, snapshot), MapParcelSelection(cart?.ShipmentParcelSelection));
    }

    private static AdminShipmentParcelSelection? MapParcelSelection(ShipmentParcelSelection? selection) =>
        selection is null ? null : new(selection.ItemsVersion, selection.RecommendedBoxTypeId,
            selection.RecommendedWeightGrams, selection.BoxTypeId, selection.TotalWeightGrams,
            selection.Provider, selection.State);

    private static AdminShipmentParcelSuggestion? MapParcelSuggestion(Cart? cart, OrderSnapshot snapshot)
    {
        if (cart is null)
        {
            return null;
        }
        var active = snapshot.PhysicalPurchases.Where(item => item.CartId == cart.Id && item.RemainingQuantity > 0).ToArray();
        if (active.Length == 0 || active.Any(item => !item.HasParcelFacts))
        {
            return null;
        }
        try
        {
            var parcel = CartShipmentParcel.Build(cart.Id, active, null);
            return new(parcel.BoxTypeId, parcel.TotalWeightGrams, parcel.LengthCm, parcel.WidthCm,
                parcel.HeightCm, CartShipmentParcel.ItemsVersion(active));
        }
        catch (DomainException)
        {
            return null;
        }
    }

    private static OrderShippingAddress? MapShippingAddress(Cart? cart)
    {
        var address = cart?.ShippingAddress;
        return address is null
            ? null
            : new OrderShippingAddress(
                address.Version,
                address.Province,
                address.City,
                address.PostalCode,
                address.FullAddress,
                address.RecipientName,
                address.RecipientPhone);
    }

    private static ShippingOriginView? MapShippingOrigin(Cart? cart)
    {
        if (string.IsNullOrWhiteSpace(cart?.ShippingOriginId))
        {
            return null;
        }

        return new ShippingOriginView(cart.ShippingOriginId, cart.ShippingOriginLabel);
    }
}
