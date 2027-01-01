using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.Commands.RefreshPhysicalShipment;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Delivery.Services;
using ByeMoney.Application.Modules.Purchases.Notifications.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using MediatR;

namespace ByeMoney.Application.Modules.Purchases.Commands.CreatePhysicalShipment;

/// <summary>
/// ساخت یک مرسوله برای همهٔ اقلام فیزیکیِ فعال یک سبد، از طریق پورت عمومی
/// <see cref="IShipmentProviderClient"/>. فراخوانی واسط بیرون از تراکنش و قفل است:
/// اول رزرو کوتاه روی همهٔ اقلام فعال، بعد HTTP، و در پایان نتیجه در یک تراکنش
/// روی همان اقلام ذخیره می‌شود تا از هم جدا نمانند.
/// </summary>
public sealed class CreatePhysicalShipmentCommandHandler(
    IRepository<PhysicalProductPurchase, PhysicalProductPurchaseId> repository,
    IPhysicalDeliveryStore deliveryStore,
    IEnumerable<IShipmentProviderClient> shipmentClients,
    IUnitOfWork unitOfWork,
    IShippingOriginCityReader? originCities = null,
    IShippingCollectionReader? collectionTypes = null,
    IOrderNotificationPublisher? notificationPublisher = null,
    IShippingRegionAccessService? regionAccess = null,
    ICurrentUserService? currentUser = null) :
    IRequestHandler<CreatePhysicalShipmentCommand, CreatePhysicalShipmentResponse>
{
    /// <summary>
    /// مهلت رزرو ساخت. بدترین حالت کلاینت سه تایم‌اوت ۲۰ ثانیه‌ای است (خواندن، ساخت، خواندن دوباره)؛
    /// مهلت با فاصلهٔ ایمن پنج دقیقه انتخاب شده و از جمع تایم‌اوت‌های واقعی بیشتر است.
    /// </summary>
    public static readonly TimeSpan RequestLease = TimeSpan.FromMinutes(5);

    public async Task<CreatePhysicalShipmentResponse> Handle(
        CreatePhysicalShipmentCommand request, CancellationToken ct)
    {
        var owner = await deliveryStore.FindCartOwnerAsync(request.CartId, ct)
            ?? throw new NotFoundException(OrderErrors.CartNotFound);

        if (regionAccess is not null)
        {
            var regionId = await deliveryStore.GetCartShippingRegionIdAsync(request.CartId, ct);
            await regionAccess.EnsureCanAccessRegionAsync(regionId, ct);
        }

        var client = ShipmentClientSelector.Resolve(shipmentClients, request.Provider);
        if (client is null || !client.IsConfigured)
        {
            throw new DomainException(OrderErrors.ShipmentProviderUnavailable);
        }

        var address = await deliveryStore.GetCartShippingAddressAsync(request.CartId, ct);
        if (address is null || !address.IsValid())
        {
            throw new DomainException(OrderErrors.ShipmentAddressRequired);
        }

        var originId = await deliveryStore.GetCartShippingOriginIdAsync(request.CartId, ct);
        if (string.IsNullOrWhiteSpace(originId))
        {
            throw new DomainException(OrderErrors.ShipmentOriginRequired);
        }

        var snapshot = await deliveryStore.GetCartShippingSnapshotAsync(request.CartId, ct);
        ShipmentDispatch dispatch;
        ShipmentSenderSnapshot? frozenSender = null;
        int? frozenDestinationCityCode = null;

        if (snapshot is not null)
        {
            if (!snapshot.IsValidForShipment())
            {
                throw new DomainException(OrderErrors.ShipmentOriginProfileIncomplete);
            }

            // در مسیر facts، فرستنده، کد مقصد، روش جمع‌آوری، شرکت حمل و سرویس فقط از snapshot ثابت سفارش می‌آیند.
            dispatch = new ShipmentDispatch(
                ShippingCollectionTypeCodes.ToCode(snapshot.CollectionType),
                ShippingDispatchCodes.NormalizeCourier(snapshot.CourierCode),
                ShippingDispatchCodes.NormalizeService(snapshot.ServiceType));
            frozenSender = new ShipmentSenderSnapshot(
                snapshot.Sender.FirstName,
                snapshot.Sender.LastName,
                snapshot.Sender.MobileNo,
                snapshot.Sender.TelephoneNo,
                snapshot.Sender.CompanyName,
                snapshot.Sender.NationalCode,
                snapshot.Sender.Address,
                snapshot.Sender.CityId,
                snapshot.Sender.CityName,
                snapshot.Sender.PostCode,
                snapshot.Sender.Lat,
                snapshot.Sender.Lon);
            frozenDestinationCityCode = snapshot.DestinationCityCode;
        }
        else
        {
            var frozenCityId = await deliveryStore.GetCartShippingOriginCityIdAsync(request.CartId, ct);
            if (frozenCityId is int quotedCityId &&
                originCities?.GetCityId(originId) != quotedCityId)
            {
                throw new DomainException(OrderErrors.ShipmentOriginCityMismatch);
            }

            dispatch = await ResolveDispatchAsync(ct);
        }

        var requestPackaging = await deliveryStore.GetCartRequestPostexPackagingAsync(request.CartId, ct);
        var claimed = await ClaimAsync(request, client.Provider, owner, ct);

        var createResult = await client.CreateOrGetParcelAsync(
            BuildRequest(
                request.CartId,
                claimed.Parcel,
                address,
                originId,
                dispatch,
                requestPackaging,
                frozenSender,
                frozenDestinationCityCode),
            ct);

        if (createResult.Outcome == ShipmentCreateOutcome.Uncertain)
        {
            throw new DomainException(
                string.IsNullOrWhiteSpace(createResult.ErrorMessage)
                    ? OrderErrors.ShipmentOutcomeUnknown
                    : createResult.ErrorMessage);
        }

        if (createResult.Outcome is ShipmentCreateOutcome.Failed or ShipmentCreateOutcome.NotConfigured)
        {
            await ReleaseReservationAsync(request.CartId, claimed.Lines, owner, claimed.IsRetry, claimed.AttemptId, ct);
            throw new DomainException(
                string.IsNullOrWhiteSpace(createResult.ErrorMessage)
                    ? OrderErrors.ShipmentCreateFailed
                    : createResult.ErrorMessage);
        }

        var commit = await CommitResultAsync(request.CartId, claimed.Lines, client, createResult, owner, claimed.AttemptId, ct);
        if (commit.Response.DeliveryStatus == nameof(PhysicalDeliveryStatus.Shipped) && notificationPublisher is not null)
        {
            await notificationPublisher.NotifyOrderShippedAsync(
                owner.BuyerId, commit.ScopeId, request.CartId, commit.Response.TrackingCode, ct);
        }

        return commit.Response;
    }

    /// <summary>
    /// روش جمع‌آوری، کوریر و سرویس را پیش از رزرو از استرپی می‌خواند.
    /// نبود خواننده فقط در آزمون است و پیش‌فرض مصوب را می‌دهد.
    /// قطع استرپی مرسوله نمی‌سازد. کوریر یا سرویس تهی روی پاسخ موفق به پیش‌فرض برمی‌گردد.
    /// </summary>
    private async Task<ShipmentDispatch> ResolveDispatchAsync(CancellationToken ct)
    {
        if (collectionTypes is null)
        {
            return ShipmentDispatch.Defaults;
        }

        var read = await collectionTypes.ReadAsync(ct);
        if (read.Status != ShippingCollectionStatus.Found ||
            !ShippingCollectionTypes.IsAllowed(read.CollectionType, out var normalized))
        {
            throw new DomainException(OrderErrors.ShipmentCollectionTypeUnavailable);
        }

        return new ShipmentDispatch(
            normalized,
            ShippingDispatchCodes.NormalizeCourier(read.CourierCode),
            ShippingDispatchCodes.NormalizeService(read.ServiceType));
    }

    /// <summary>اعتبارسنجی دوباره، ساخت بدنهٔ مرسوله و رزرو همهٔ اقلام فعال؛ هیچ فراخوانی واسط اینجا نیست.</summary>
    private async Task<ShipmentClaim> ClaimAsync(
        CreatePhysicalShipmentCommand request, string provider, PhysicalPurchaseOwner owner, CancellationToken ct) =>
        await deliveryStore.ExecuteLockedAsync(owner.BuyerId, request.CartId, async () =>
        {
            var cartId = request.CartId;
            var active = ActiveItems(await deliveryStore.GetPurchasesAsync(cartId, ct));
            var cart = await deliveryStore.GetCartForUpdateAsync(cartId, ct);
            if (cart?.CancelledPostexShipment is not null)
            {
                throw new ConflictDomainException(OrderErrors.PostexShipmentResetNotAllowed);
            }
            EnsureShippable(active);
            var version = CartShipmentParcel.ItemsVersion(active);
            if ((request.ItemsVersion is not null && request.ItemsVersion != version) ||
                (request.TotalWeightGrams.HasValue && request.ItemsVersion is null))
            {
                throw new ConflictDomainException(OrderErrors.ShipmentParcelChanged);
            }

            var prior = cart?.ShipmentParcelSelection;
            if (prior is not null && (prior.State != ShipmentParcelSelection.PendingState || prior.ItemsVersion != version ||
                !string.Equals(prior.Provider, provider, StringComparison.OrdinalIgnoreCase) ||
                (request.BoxTypeId.HasValue && request.BoxTypeId != prior.BoxTypeId) ||
                (request.TotalWeightGrams.HasValue && request.TotalWeightGrams != prior.TotalWeightGrams)))
            {
                throw new ConflictDomainException(OrderErrors.ShipmentParcelChanged);
            }

            var recommended = CartShipmentParcel.Build(cartId, active, null);
            var parcel = CartShipmentParcel.Build(cartId, active,
                prior?.BoxTypeId ?? request.BoxTypeId, prior?.TotalWeightGrams ?? request.TotalWeightGrams);

            var now = DateTime.UtcNow;
            var started = new List<PhysicalProductPurchase>();
            foreach (var item in active)
            {
                if (!item.TryBeginShipmentRequest(now, RequestLease))
                {
                    foreach (var startedItem in started)
                    {
                        startedItem.AbandonShipmentRequest();
                    }

                    throw new ConflictDomainException(OrderErrors.ShipmentRequestInProgress);
                }

                started.Add(item);
            }

            foreach (var item in started)
            {
                repository.Update(item);
            }

            var attemptId = Guid.NewGuid();
            if (cart is not null)
            {
                cart.SetShipmentParcelSelection((prior ?? new ShipmentParcelSelection(version, recommended.BoxTypeId,
                    recommended.TotalWeightGrams, parcel.BoxTypeId, parcel.TotalWeightGrams, provider)) with { AttemptId = attemptId });
            }
            await unitOfWork.SaveChangesAsync(ct);
            return new ShipmentClaim(
                started.Select(item => new ClaimedLine(item.Id.Value, item.RemainingQuantity)).ToList(),
                parcel, prior is not null, attemptId);
        }, ct);

    /// <summary>آزادکردن رزرو پس از رد صریح واسط؛ یک تراکنش تا پاک‌شدن رزرو حتماً commit شود.</summary>
    private async Task ReleaseReservationAsync(
        Guid cartId,
        IReadOnlyList<ClaimedLine> claimed,
        PhysicalPurchaseOwner owner,
        bool isRetry,
        Guid attemptId,
        CancellationToken ct) =>
        await deliveryStore.ExecuteLockedAsync(owner.BuyerId, cartId, async () =>
        {
            var cart = await deliveryStore.GetCartForUpdateAsync(cartId, ct);
            if (cart?.ShipmentParcelSelection is { } selection && selection.AttemptId != attemptId)
            {
                return false;
            }
            if (!isRetry)
            {
                cart?.SetShipmentParcelSelection(null);
            }
            var purchases = await deliveryStore.GetPurchasesAsync(cartId, ct);
            foreach (var line in claimed)
            {
                var item = purchases.FirstOrDefault(purchase => purchase.Id.Value == line.PurchaseId);
                if (item is null)
                {
                    continue;
                }

                item.AbandonShipmentRequest();
                repository.Update(item);
            }

            await unitOfWork.SaveChangesAsync(ct);
            return true;
        }, ct);

    /// <summary>
    /// ثبت نتیجه روی همهٔ اقلامی که در رزرو بودند. قلمی که در این فاصله کامل لغو شده
    /// ارجاع مرسوله را می‌گیرد تا مرسوله گم نشود، ولی «ارسال‌شده» نمی‌شود.
    /// </summary>
    private async Task<CommitOutcome> CommitResultAsync(
        Guid cartId,
        IReadOnlyList<ClaimedLine> claimed,
        IShipmentProviderClient client,
        ShipmentCreateResult createResult,
        PhysicalPurchaseOwner owner,
        Guid attemptId,
        CancellationToken ct) =>
        await deliveryStore.ExecuteLockedAsync(owner.BuyerId, cartId, async () =>
        {
            var cart = await deliveryStore.GetCartForUpdateAsync(cartId, ct);
            if (cart?.CancelledPostexShipment is not null)
            {
                throw new ConflictDomainException(OrderErrors.PostexShipmentResetNotAllowed);
            }

            if (cart?.ShipmentParcelSelection is { } current && current.AttemptId != attemptId)
            {
                throw new ConflictDomainException(OrderErrors.ShipmentRequestInProgress);
            }

            var parcelId = createResult.ProviderParcelId?.Trim();
            if (string.IsNullOrWhiteSpace(parcelId))
            {
                throw new DomainException(OrderErrors.ShipmentOutcomeUnknown);
            }

            if (await deliveryStore.IsProviderParcelAssignedToAnotherCartAsync(
                    client.Provider, parcelId, cartId, ct))
            {
                throw new ConflictDomainException(OrderErrors.ShipmentParcelAlreadyAssigned);
            }

            var purchases = await deliveryStore.GetPurchasesAsync(cartId, ct);
            var targets = new List<PhysicalProductPurchase>(claimed.Count);
            foreach (var line in claimed)
            {
                var item = purchases.FirstOrDefault(purchase => purchase.Id.Value == line.PurchaseId)
                    ?? throw new NotFoundException(OrderErrors.PhysicalPurchaseNotFound);
                targets.Add(item);
            }

            if (targets.Any(item =>
                    item.RemainingQuantity > 0 &&
                    item.DeliveryStatus != PhysicalDeliveryStatus.Preparing))
            {
                throw new ConflictDomainException(OrderErrors.ShipmentNotAllowed);
            }

            var now = DateTime.UtcNow;
            var pendingPayment = createResult.Outcome == ShipmentCreateOutcome.PendingPayment;
            var hasBarcode = PhysicalProductPurchase.IsUsablePostalTrackingCode(createResult.TrackingCode);
            var shippedAny = false;
            var cancelledAny = false;

            foreach (var item in targets)
            {
                if (item.DeliveryStatus != PhysicalDeliveryStatus.Preparing)
                {
                    throw new ConflictDomainException(OrderErrors.ShipmentNotAllowed);
                }

                var line = claimed.First(entry => entry.PurchaseId == item.Id.Value);
                var cancelled = item.RemainingQuantity == 0;
                if (cancelled)
                {
                    cancelledAny = true;
                }

                if (!cancelled && !pendingPayment && hasBarcode)
                {
                    item.MarkShipped(createResult.TrackingCode, client.Provider, parcelId);
                    item.RememberTrackingUrl(createResult.TrackingUrl);
                    shippedAny = true;
                }
                else
                {
                    item.RememberCarrierParcel(client.Provider, parcelId, line.Quantity);
                    item.RememberTrackingUrl(createResult.TrackingUrl);
                    item.AbandonShipmentRequest();
                    if (pendingPayment)
                    {
                        item.MarkCarrierPaymentPending(now);
                    }
                    else
                    {
                        item.ClearCarrierPaymentPending();
                    }
                }

                repository.Update(item);
            }

            if (cart?.ShipmentParcelSelection is { } selection)
            {
                cart.SetShipmentParcelSelection(selection with
                {
                    State = createResult.ExistingBeforeWrite || createResult.Outcome == ShipmentCreateOutcome.AlreadyExists
                        ? ShipmentParcelSelection.UnverifiedState : ShipmentParcelSelection.SubmittedState
                });
            }

            await unitOfWork.SaveChangesAsync(ct);
            await deliveryStore.RecordActualCarrierCostAsync(
                cartId, createResult.ActualCarrierCostIrr, createResult.ActualCarrierCostCurrency, now, ct);

            if (currentUser?.UserId is Guid adminId)
            {
                await deliveryStore.RecordLastEditedByAdminAsync(cartId, adminId, now, ct);
            }

            var representative = targets.FirstOrDefault(item => item.RemainingQuantity > 0) ?? targets[0];
            var warning = cancelledAny
                ? OrderErrors.ShipmentQuantityMismatch
                : pendingPayment
                    ? OrderErrors.ShipmentPaymentPendingHelp
                    : shippedAny
                        ? null
                        : OrderErrors.ShipmentTrackingCodePending;

            var outcome = shippedAny
                ? createResult.Outcome == ShipmentCreateOutcome.AlreadyExists
                    ? nameof(ShipmentCreateOutcome.AlreadyExists)
                    : nameof(ShipmentCreateOutcome.Created)
                : cancelledAny
                    ? nameof(ShipmentCreateOutcome.AlreadyExists)
                    : pendingPayment
                        ? nameof(ShipmentCreateOutcome.PendingPayment)
                        : nameof(PhysicalShipmentRefreshOutcome.AwaitingTrackingCode);

            var response = new CreatePhysicalShipmentResponse(
                cartId,
                representative.DeliveryStatus.ToString(),
                representative.ShippedAtUtc,
                representative.TrackingCode,
                representative.TrackingProvider,
                representative.ProviderParcelId,
                outcome,
                warning,
                representative.CarrierPaymentPendingSinceUtc);

            return new CommitOutcome(response, representative.ScopeId);
        }, ct);

    private static List<PhysicalProductPurchase> ActiveItems(
        IReadOnlyList<PhysicalProductPurchase> purchases) =>
        purchases
            .Where(purchase => purchase.RemainingQuantity > 0)
            .OrderBy(purchase => purchase.Id.Value)
            .ToList();

    private static void EnsureShippable(IReadOnlyList<PhysicalProductPurchase> active)
    {
        if (active.Count == 0)
        {
            throw new DomainException(OrderErrors.ShipmentNoActiveItems);
        }

        if (active.Any(item =>
                item.DeliveryStatus is PhysicalDeliveryStatus.Shipped or PhysicalDeliveryStatus.Delivered))
        {
            throw new DomainException(OrderErrors.ShipmentAlreadyDispatched);
        }

        if (active.Any(item => item.DeliveryStatus != PhysicalDeliveryStatus.Preparing))
        {
            throw new DomainException(OrderErrors.ShipmentNotAllowed);
        }

        if (active.Any(item => !item.HasParcelFacts))
        {
            throw new DomainException(OrderErrors.ShipmentParcelRequired);
        }
    }

    private static ShipmentCreateRequest BuildRequest(
        Guid cartId,
        ShipmentParcelDetails parcel,
        ShippingAddress address,
        string originId,
        ShipmentDispatch dispatch,
        bool requestPackaging,
        ShipmentSenderSnapshot? sender,
        int? destinationCityCode) =>
        new(
            new ShipmentParty(
                address.RecipientName,
                address.RecipientPhone,
                Telephone: address.RecipientPhone,
                NationalCode: null,
                CompanyName: null,
                address.FullAddress,
                address.City,
                address.Province,
                address.PostalCode,
                address.CityDocumentId),
            parcel,
            Remark: $"ByeMoney cart {cartId:N}",
            OriginId: originId.Trim(),
            CollectionType: dispatch.CollectionType,
            CourierCode: dispatch.CourierCode,
            ServiceType: dispatch.ServiceType,
            RequestPackaging: requestPackaging,
            Sender: sender,
            DestinationCityCode: destinationCityCode);

    private sealed record ShipmentDispatch(string CollectionType, string CourierCode, string ServiceType)
    {
        public static ShipmentDispatch Defaults { get; } = new(
            ShippingCollectionTypes.Default,
            ShippingDispatchCodes.DefaultCourier,
            ShippingDispatchCodes.DefaultServiceType);
    }

    private sealed record ClaimedLine(Guid PurchaseId, int Quantity);

    private sealed record ShipmentClaim(IReadOnlyList<ClaimedLine> Lines, ShipmentParcelDetails Parcel, bool IsRetry, Guid AttemptId);

    private sealed record CommitOutcome(CreatePhysicalShipmentResponse Response, string ScopeId);
}
