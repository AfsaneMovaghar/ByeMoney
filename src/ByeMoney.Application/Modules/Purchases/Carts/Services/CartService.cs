using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Application.Modules.Purchases.Interfaces;
using ByeMoney.Application.Modules.Purchases.Services;
using ByeMoney.Application.Modules.Wallet.Commands.CreateTopUpRequest;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Settings;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

public sealed class CartService(
    ICartStore store,
    ICartPricingClient pricing,
    IUserRepository users,
    IWalletRepository wallets,
    ISystemSettingRepository settings,
    ICoursePurchaseRepository purchases,
    ITopUpRequestRepository topUps,
    IShippingOriginCityReader? originCities = null,
    ILogger<CartService>? logger = null,
    ICheckoutReplacementStore? replacementStore = null,
    CheckoutReplacementCoordinator? replacementCoordinator = null,
    FactsCheckoutPricing? factsPricing = null,
    ShippingFactsOptions? factsOptions = null)
{
    internal static bool OriginMatches(IShippingOriginCityReader? cities, string? originId, int? quotedCityId) =>
        quotedCityId is null || cities?.GetCityId(originId) == quotedCityId;
    public Task<Result<CartResponse>> PrepareAsync(
        Guid buyerId,
        Guid id,
        string[] ids,
        string? code,
        CancellationToken ct) =>
        PrepareAsync(buyerId, id, ids.Select(x => new CartItemInput(x, ProductItemType.Course, 1)).ToArray(), code, ct);

    public Task<Result<CartResponse>> PrepareAsync(
        Guid buyerId,
        Guid id,
        CartItemInput[] items,
        string? code,
        CancellationToken ct) =>
        PrepareAsync(buyerId, id, items, code, replaceTarget: null, ct);

    public Task<Result<CartResponse>> PrepareAsync(
        Guid buyerId,
        Guid id,
        CartItemInput[] items,
        string? code,
        CheckoutReplaceTarget? replaceTarget,
        CancellationToken ct,
        Guid? expectedReservationId = null) =>
        PrepareCoreAsync(
            buyerId,
            id,
            items,
            user => Cart.Create(id, buyerId, user.ExternalUserId, items, code, FinancialScope.TarheElahi, factsOptions?.Enabled == true),
            enforceSingleActiveBuyerCart: true,
            replaceTarget,
            expectedReservationId,
            ct);

    /// <summary>
    /// آماده‌سازی سبد سفارش دستی ادمین به‌نام خریدار؛ همان quote، قاعدهٔ فصل/والد و رزرو سبد عادی، بدون کوپن.
    /// </summary>
    public async Task<Result<CartResponse>> PrepareAdminOrderAsync(
        Guid buyerId,
        Guid id,
        CartItemInput[] items,
        Guid adminUserId,
        string? freeReason,
        CancellationToken ct)
    {
        // تکرار درخواست پس از پرداخت باید همان سبد را برگرداند؛ پیش‌چک «خریده‌شده» در آماده‌سازی،
        // اقلام همین سبد را خرید قبلی می‌شمارد و تکرار را به‌اشتباه رد می‌کند.
        var paid = await FindPaidAdminOrderAsync(buyerId, id, items, adminUserId, freeReason, ct);
        if (paid is not null)
        {
            return paid;
        }

        var existing = await FindVisibleAsync(id, buyerId, ct);
        Guid? expectedReservationId = null;
        if (existing is { Status: CartStatus.Failed or CartStatus.Expired } &&
            existing.CreatedByAdminUserId == adminUserId &&
            existing.AdminFreeReason == freeReason?.Trim())
        {
            expectedReservationId = existing.ReservationId;
        }

        var prepared = await PrepareCoreAsync(
            buyerId,
            id,
            items,
            user => Cart.CreateAdminOrder(id, buyerId, user.ExternalUserId, items, adminUserId, freeReason, FinancialScope.TarheElahi, factsOptions?.Enabled == true),
            enforceSingleActiveBuyerCart: false,
            replaceTarget: null,
            expectedReservationId: expectedReservationId,
            ct);

        // درخواست هم‌زمان یکسان ممکن است میان دو چک همین سبد را پرداخت کرده باشد؛ آن را تکرار موفق بدان.
        if (prepared.ErrorCode == CartErrorCodes.Conflict)
        {
            return await FindPaidAdminOrderAsync(buyerId, id, items, adminUserId, freeReason, ct) ?? prepared;
        }

        return prepared;
    }

    private async Task<Result<CartResponse>?> FindPaidAdminOrderAsync(
        Guid buyerId,
        Guid id,
        CartItemInput[] items,
        Guid adminUserId,
        string? freeReason,
        CancellationToken ct)
    {
        var existing = await FindVisibleAsync(id, buyerId, ct);
        if (existing is not { Status: CartStatus.Paid })
        {
            return null;
        }

        var requested = Cart.CreateAdminOrder(id, buyerId, existing.BuyerExternalUserId, items, adminUserId, freeReason, FinancialScope.TarheElahi);
        if (!existing.Matches(requested.RequestedItemSignatures, requested.CouponCode) ||
            !existing.HasSameAdminOrder(requested))
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        return await ResponseAsync(existing, ct);
    }

    private async Task<Result<CartResponse>> PrepareCoreAsync(
        Guid buyerId,
        Guid id,
        CartItemInput[] items,
        Func<User, Cart> createCart,
        bool enforceSingleActiveBuyerCart,
        CheckoutReplaceTarget? replaceTarget,
        Guid? expectedReservationId,
        CancellationToken ct)
    {
        var user = await users.GetByIdAsync(new UserId(buyerId), ct);
        if (user is null)
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (!user.IsActive)
        {
            return Result<CartResponse>.Forbidden(ApplicationErrors.Gift_UserBlocked, CartErrorCodes.UserInactive);
        }

        var courseExternalIds = items
            .Where(x => x.Type != ProductItemType.Product)
            .Select(x => x.ExternalId)
            .Distinct()
            .ToArray();

        if (courseExternalIds.Length > 0 && await purchases.HasPurchasedAnyAsync(new UserId(buyerId), courseExternalIds, ct: ct))
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (expectedReservationId.HasValue)
        {
            var expectedCart = await FindVisibleAsync(id, buyerId, ct);
            if (expectedCart is null || expectedCart.ReservationId != expectedReservationId.Value)
            {
                return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }
        }

        if (enforceSingleActiveBuyerCart && replacementCoordinator is not null)
        {
            var replaced = await replacementCoordinator.EnsureCanStartAsync(
                buyerId,
                FinancialScope.TarheElahi,
                CheckoutReplaceTarget.CartType,
                id,
                replaceTarget,
                ct);
            if (replaced.IsFailure)
            {
                return Copy<CartResponse>(replaced);
            }
        }

        await using var buyerLock = enforceSingleActiveBuyerCart && replacementCoordinator is null
            ? await store.AcquireBuyerPrepareLockAsync(buyerId, ct)
            : null;

        if (enforceSingleActiveBuyerCart && replacementCoordinator is null)
        {
            var replaced = await ReleaseAndCloseOtherActiveCartAsync(buyerId, id, ct);
            if (replaced.IsFailure)
            {
                return Copy<CartResponse>(replaced);
            }
        }

        var created = await store.CreateAsync(createCart(user), ct);
        if (created.IsFailure)
        {
            return Copy<CartResponse, Cart>(created);
        }

        var cart = created.Value;
        if (cart.FactsSelection is { } selection &&
            !selection.OrderBy(x => x.Type).ThenBy(x => x.ExternalId, StringComparer.Ordinal)
                .SequenceEqual(items.OrderBy(x => x.Type).ThenBy(x => x.ExternalId, StringComparer.Ordinal)))
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (expectedReservationId.HasValue && cart.ReservationId != expectedReservationId.Value)
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (replacementStore is not null && replacementCoordinator is not null)
        {
            var shouldCheckReopen = cart.Status == CartStatus.AwaitingTopUp ||
                (cart.Status is CartStatus.Preparing or CartStatus.Ready && cart.ExpiresAtUtc <= DateTime.UtcNow) ||
                (cart.Status == CartStatus.Ready && !cart.CanFreezeSalesSnapshot());
            if (shouldCheckReopen)
            {
                var decision = await replacementStore.DecideSameCartReopenAsync(
                    buyerId,
                    FinancialScope.TarheElahi,
                    id,
                    expectedReservationId,
                    ct);
                if (decision.Failure is not null)
                {
                    return Copy<CartResponse>(decision.Failure);
                }

                if (decision.CartToRelease is { } toRelease)
                {
                    var released = await replacementCoordinator.ReleaseCartAsync(toRelease, buyerId, ct);
                    if (released.IsFailure)
                    {
                        return Copy<CartResponse>(released);
                    }
                }

                cart = (await FindVisibleAsync(id, buyerId, ct))!;
            }
        }
        else
        {
            if (cart.Status == CartStatus.AwaitingTopUp && cart.TopUpRequestId is Guid previousTopUpId)
            {
                var previousTopUp = await topUps.GetByIdAsync(new TopUpRequestId(previousTopUpId), ct);
                var canReopenAwaitingTopUp = previousTopUp is not null &&
                    (previousTopUp.IsExceptionalConfirmation ||
                     previousTopUp.Status is TopUpStatus.Pending or TopUpStatus.UnderReview or TopUpStatus.Rejected or TopUpStatus.Unresolved or TopUpStatus.ManuallyRefunded);
                if (canReopenAwaitingTopUp)
                {
                    if (!expectedReservationId.HasValue || expectedReservationId.Value != cart.ReservationId)
                    {
                        return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
                    }

                    var release = await pricing.TransitionAsync(
                        new(cart.ReservationId, cart.BuyerExternalUserId),
                        "release",
                        ct);
                    if (release.IsFailure)
                    {
                        return Copy<CartResponse>(release);
                    }

                    await store.FailAsync(id, buyerId, false, cart.ReservationId, ct);
                    await store.RecordSynchronizationAsync(id, buyerId, true, null, cart.ReservationId, ct);
                    cart = (await FindVisibleAsync(id, buyerId, ct))!;
                }
            }

            if (cart.Status is CartStatus.Preparing or CartStatus.Ready && cart.ExpiresAtUtc <= DateTime.UtcNow)
            {
                if (!expectedReservationId.HasValue || expectedReservationId.Value != cart.ReservationId)
                {
                    return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
                }

                var release = await pricing.TransitionAsync(
                    new(cart.ReservationId, cart.BuyerExternalUserId),
                    "release",
                    ct);
                if (release.IsFailure)
                {
                    return Copy<CartResponse>(release);
                }

                await store.FailAsync(id, buyerId, true, cart.ReservationId, ct);
                await store.RecordSynchronizationAsync(id, buyerId, true, null, cart.ReservationId, ct);
                cart = (await FindVisibleAsync(id, buyerId, ct))!;
            }

            if (cart.Status is CartStatus.Ready or CartStatus.AwaitingTopUp && !cart.CanFreezeSalesSnapshot())
            {
                if (!expectedReservationId.HasValue || expectedReservationId.Value != cart.ReservationId)
                {
                    return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
                }

                var release = await pricing.TransitionAsync(
                    new(cart.ReservationId, cart.BuyerExternalUserId),
                    "release",
                    ct);
                if (release.IsFailure)
                {
                    return Copy<CartResponse>(release);
                }

                await store.FailAsync(id, buyerId, false, cart.ReservationId, ct);
                await store.RecordSynchronizationAsync(id, buyerId, true, null, cart.ReservationId, ct);
                cart = (await FindVisibleAsync(id, buyerId, ct))!;
            }
        }

        if (expectedReservationId.HasValue && cart.ReservationId != expectedReservationId.Value)
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (cart.Status is CartStatus.Failed or CartStatus.Expired)
        {
            if (!expectedReservationId.HasValue || expectedReservationId.Value != cart.ReservationId)
            {
                return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            await SynchronizeAsync(id, buyerId, ct);
            var synchronized = await FindVisibleAsync(id, buyerId, ct);
            if (synchronized?.ReservationId == cart.ReservationId && !synchronized.Synchronized)
            {
                return Result<CartResponse>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
            }

            var reopened = await store.ReopenAsync(id, buyerId, expectedReservationId.Value, ct);
            if (reopened.IsFailure)
            {
                return Copy<CartResponse, Cart>(reopened);
            }

            cart = reopened.Value;
        }

        if (cart.Status == CartStatus.Preparing && cart.ExpiresAtUtc > DateTime.UtcNow)
        {
            var prepared = await PrepareQuoteAsync(cart, items, ct);
            if (prepared.IsFailure)
            {
                return Copy<CartResponse, Cart>(prepared);
            }

            cart = prepared.Value;
        }

        if (cart.Status == CartStatus.Ready)
        {
            if (cart.ExpiresAtUtc <= DateTime.UtcNow)
            {
                return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            var available = await pricing.TransitionAsync(new(cart.ReservationId, cart.BuyerExternalUserId), "check", ct);
            if (available.IsFailure)
            {
                return Copy<CartResponse>(available);
            }
        }

        return await ResponseAsync(cart, ct);
    }

    private async Task<Result<Cart>> PrepareQuoteAsync(Cart cart, IReadOnlyList<CartItemInput> items, CancellationToken ct)
    {
        var id = cart.Id;
        var buyerId = cart.BuyerId.Value;
        var quoteRequest = new CartQuoteRequest(cart.ReservationId, cart.BuyerExternalUserId, cart.CouponCode, items);
        var quote = cart.FactsSelection is { } selected
            ? await factsPricing!.PrepareSingleAsync(cart, selected, ct)
            : await pricing.PrepareAsync(quoteRequest, ct);
        if (quote.IsFailure)
        {
            if (quote.ErrorCode != CartErrorCodes.Unavailable)
            {
                await FailPreparationAsync(cart, ct);
                await SynchronizeAsync(id, buyerId, ct);
            }

            return Copy<Cart, CartQuote>(quote);
        }

        if (quote.Value.CartId != cart.ReservationId ||
            quote.Value.BuyerExternalUserId != cart.BuyerExternalUserId ||
            quote.Value.CouponCode != cart.CouponCode)
        {
            return Result<Cart>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
        }

        var quoteProductIds = quote.Value.Items
            .Where(x => x.Type != ProductItemType.Product)
            .Select(x => x.ExternalItemId)
            .ToArray();
        var quoteParentIds = quote.Value.Items
            .Where(x => x.Type == ProductItemType.CourseChapter && !string.IsNullOrEmpty(x.ParentExternalId))
            .Select(x => x.ParentExternalId!)
            .Distinct()
            .ToArray();

        if (await purchases.HasPurchasedAnyAsync(new UserId(buyerId), quoteProductIds, quoteParentIds, ct))
        {
            await FailPreparationAsync(cart, ct);
            await SynchronizeAsync(id, buyerId, ct);
            return Result<Cart>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (cart.FactsSelection is null && !OriginMatches(originCities, quote.Value.ShippingOriginId, quote.Value.ShippingOriginCityId))
        {
            var release = await pricing.TransitionAsync(new(cart.ReservationId, cart.BuyerExternalUserId), "release", ct);
            if (release?.IsSuccess == true)
            {
                await FailPreparationAsync(cart, ct);
                await store.RecordSynchronizationAsync(id, buyerId, true, null, cart.ReservationId, ct);
            }

            return Result<Cart>.Conflict(CartErrors.OriginCityMismatch, CartErrorCodes.Conflict);
        }

        try
        {
            cart = quote.Value.ShippingSnapshot is not null
                ? await store.SetQuoteAsync(
                    id,
                    buyerId,
                    quote.Value.Items,
                    quote.Value.ShippingAmountInNoor,
                    quote.Value.ShippingRuleLabel,
                    quote.Value.ShippingAddress,
                    quote.Value.ShippingOriginId,
                    quote.Value.ShippingOriginLabel,
                    quote.Value.ShippingOriginCityId,
                    quote.Value.PackagingAmountInNoor,
                    quote.Value.EstimatedCarrierCostIrr,
                    quote.Value.RequestPostexPackaging,
                    quote.Value.ShippingSnapshot,
                    cart.ReservationId,
                    ct)
                : quote.Value.PackagingAmountInNoor is null &&
                    quote.Value.EstimatedCarrierCostIrr is null &&
                    !quote.Value.RequestPostexPackaging
                ? await store.SetQuoteAsync(
                    id,
                    buyerId,
                    quote.Value.Items,
                    quote.Value.ShippingAmountInNoor,
                    quote.Value.ShippingRuleLabel,
                    quote.Value.ShippingAddress,
                    quote.Value.ShippingOriginId,
                    quote.Value.ShippingOriginLabel,
                    quote.Value.ShippingOriginCityId,
                    cart.ReservationId,
                    ct)
                : quote.Value.RequestPostexPackaging
                    ? await store.SetQuoteAsync(
                        id,
                        buyerId,
                        quote.Value.Items,
                        quote.Value.ShippingAmountInNoor,
                        quote.Value.ShippingRuleLabel,
                        quote.Value.ShippingAddress,
                        quote.Value.ShippingOriginId,
                        quote.Value.ShippingOriginLabel,
                        quote.Value.ShippingOriginCityId,
                        quote.Value.PackagingAmountInNoor,
                        quote.Value.EstimatedCarrierCostIrr,
                        quote.Value.RequestPostexPackaging,
                        cart.ReservationId,
                        ct)
                    : await store.SetQuoteAsync(
                        id,
                        buyerId,
                        quote.Value.Items,
                        quote.Value.ShippingAmountInNoor,
                        quote.Value.ShippingRuleLabel,
                        quote.Value.ShippingAddress,
                        quote.Value.ShippingOriginId,
                        quote.Value.ShippingOriginLabel,
                        quote.Value.ShippingOriginCityId,
                        quote.Value.PackagingAmountInNoor,
                        quote.Value.EstimatedCarrierCostIrr,
                        cart.ReservationId,
                        ct);
        }
        catch (ArgumentException)
        {
            await FailPreparationAsync(cart, ct);
            await SynchronizeAsync(id, buyerId, ct);
            return Result<Cart>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
        }
        return Result<Cart>.Success(cart);
    }

    private Task FailPreparationAsync(Cart cart, CancellationToken ct) =>
        cart.FactsSelection is null
            ? store.FailAsync(cart.Id, cart.BuyerId.Value, false, cart.ReservationId, ct)
            : store.FailPreparingAsync(cart.Id, cart.BuyerId.Value, cart.ReservationId, ct);

    private async Task<Result> ReleaseAndCloseOtherActiveCartAsync(
        Guid buyerId,
        Guid requestedCartId,
        CancellationToken ct)
    {
        var active = await store.FindActiveAsync(buyerId, FinancialScope.TarheElahi, ct);
        if (active is null || active.Id == requestedCartId)
        {
            return Result.Success();
        }

        if (active.Status == CartStatus.AwaitingTopUp)
        {
            if (active.TopUpRequestId is not Guid activeTopUpId)
            {
                return Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            var topUp = await topUps.GetByIdAsync(new TopUpRequestId(activeTopUpId), ct);
            if (topUp is null)
            {
                return Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }

            if (topUp.Status == TopUpStatus.Confirmed && !topUp.IsExceptionalConfirmation)
            {
                return Result.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }
        }
        else if (active.Status is not (CartStatus.Preparing or CartStatus.Ready))
        {
            return Result.Success();
        }

        var released = await pricing.TransitionAsync(
            new(active.ReservationId, active.BuyerExternalUserId),
            "release",
            ct);
        if (released.IsFailure)
        {
            return released;
        }

        var expired = active.Status is CartStatus.Preparing or CartStatus.Ready &&
            active.ExpiresAtUtc <= DateTime.UtcNow;
        var closed = await store.CloseReplacedCartAsync(active.Id, buyerId, active.ReservationId, expired, ct);
        return closed.IsFailure
            ? Result.Conflict(closed.ErrorMessage ?? CartErrors.Conflict, closed.ErrorCode ?? CartErrorCodes.Conflict)
            : Result.Success();
    }

    public async Task<Result<CartResponse>> CancelAsync(Guid buyerId, Guid id, CancellationToken ct)
    {
        await using var buyerLock = await store.AcquireBuyerPrepareLockAsync(buyerId, ct);

        var existing = await FindVisibleAsync(id, buyerId, ct);
        if (existing is null)
        {
            return Result<CartResponse>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound);
        }

        if (existing.Status is CartStatus.AwaitingTopUp or CartStatus.Paid)
        {
            return await ResponseAsync(existing, ct);
        }

        if (existing.Status is CartStatus.Preparing or CartStatus.Ready)
        {
            // آزادسازی رزرو استرپی باید پیش از بستن سبد قطعی شود تا در خطای ۵۰۳ سبد فعال بماند.
            var released = await pricing.TransitionAsync(
                new(existing.ReservationId, existing.BuyerExternalUserId),
                "release",
                ct);
            if (released.IsFailure)
            {
                var latest = await FindVisibleAsync(id, buyerId, ct);
                if (latest is { Status: CartStatus.AwaitingTopUp or CartStatus.Paid })
                {
                    return await ResponseAsync(latest, ct);
                }

                return Copy<CartResponse>(released);
            }

            var result = await store.CancelAsync(id, buyerId, ct);
            if (result.IsFailure)
            {
                return Copy<CartResponse, Cart>(result);
            }

            if (result.Value.Status is CartStatus.Failed or CartStatus.Expired)
            {
                await store.RecordSynchronizationAsync(id, buyerId, true, null, result.Value.ReservationId, ct);
            }

            var updated = await FindVisibleAsync(id, buyerId, ct) ?? result.Value;
            return await ResponseAsync(updated, ct);
        }

        await SynchronizeAsync(id, buyerId, ct);

        // پیش از آماده‌سازی سبد جایگزین، آزادشدن رزرو کوپن باید تأیید شده باشد.
        var cart = await FindVisibleAsync(id, buyerId, ct);
        if (cart is { Status: CartStatus.Failed or CartStatus.Expired, Synchronized: false })
        {
            return Result<CartResponse>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
        }

        return await ResponseAsync(cart!, ct);
    }

    public async Task<Result<CartResponse?>> GetActiveAsync(Guid buyerId, CancellationToken ct)
    {
        var cart = await store.FindActiveAsync(buyerId, FinancialScope.TarheElahi, ct);
        if (cart is null)
        {
            return Result<CartResponse?>.Success(null);
        }

        var response = await ResponseAsync(cart, ct);
        return response.IsSuccess
            ? Result<CartResponse?>.Success(response.Value)
            : Copy<CartResponse?, CartResponse>(response);
    }

    public async Task<Result<CartResponse>> GetAsync(Guid buyerId, Guid id, CancellationToken ct)
    {
        var cart = await FindVisibleAsync(id, buyerId, ct);
        if (cart is null)
        {
            return Result<CartResponse>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound);
        }

        return await ResponseAsync(cart, ct);
    }

    public async Task<Result<CartResponse>> PurchaseAsync(
        Guid buyerId, Guid id, CancellationToken ct, Guid? reservationId = null, decimal? expectedTotalInNoor = null)
    {
        var cart = await FindVisibleAsync(id, buyerId, ct);
        if (cart is null)
        {
            return Result<CartResponse>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound);
        }

        if (!cart.MatchesPaymentQuote(reservationId, expectedTotalInNoor))
        {
            return cart.FactsSelection is null && !expectedTotalInNoor.HasValue
                ? Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict)
                : Result<CartResponse>.Conflict(CartErrors.StaleQuote, CartErrorCodes.StaleQuote);
        }

        if (cart.Status == CartStatus.Paid)
        {
            await SynchronizeAsync(id, buyerId, ct);
            return await GetAsync(buyerId, id, ct);
        }

        if (cart.Status is not (CartStatus.Ready or CartStatus.AwaitingTopUp))
        {
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (cart.Status == CartStatus.Ready && cart.ExpiresAtUtc <= DateTime.UtcNow)
        {
            await store.FailAsync(id, buyerId, true, cart.ReservationId, ct);
            await SynchronizeAsync(id, buyerId, ct);
            return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        if (cart.TopUpRequestId is Guid topUpId)
        {
            var topUp = await topUps.GetByIdAsync(new TopUpRequestId(topUpId), ct);
            if (topUp?.Status != TopUpStatus.Confirmed || topUp.IsExceptionalConfirmation)
            {
                return Result<CartResponse>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
            }
        }

        var referenceRate = await ReadReferenceRateOrLogAsync(cart, ct);
        if (referenceRate is null)
        {
            return Result<CartResponse>.Failure(CartErrors.PurchaseUnavailable, CartErrorCodes.Unavailable);
        }

        var check = await pricing.TransitionAsync(new(cart.ReservationId, cart.BuyerExternalUserId), "check", ct);
        if (check.IsFailure)
        {
            var latest = await FindVisibleAsync(id, buyerId, ct);
            if (latest?.Status == CartStatus.Paid)
            {
                return await GetAsync(buyerId, id, ct);
            }

            if (check.ErrorCode != CartErrorCodes.Unavailable)
            {
                await store.FailAsync(id, buyerId, false, cart.ReservationId, ct);
                await SynchronizeAsync(id, buyerId, ct);
            }

            return Copy<CartResponse>(check);
        }

        var result = cart.FactsSelection is not null || expectedTotalInNoor.HasValue
            ? await store.PayAsync(id, buyerId, cart.ReservationId, ct, referenceRate, expectedTotalInNoor)
            : await store.PayAsync(id, buyerId, cart.ReservationId, ct, referenceRate);
        if (result.IsFailure)
        {
            // اختلاف مبلغ یا نسخهٔ تأییدشده نباید رزرو معتبر مشتری را ببندد.
            if (result.ErrorCode == CartErrorCodes.StaleQuote && result.Status == ResultStatus.Conflict)
            {
                return Copy<CartResponse, Cart>(result);
            }

            if (result.ErrorCode is CartErrorCodes.Conflict or CartErrorCodes.StaleQuote ||
                cart.Status == CartStatus.AwaitingTopUp)
            {
                await store.FailAsync(id, buyerId, false, cart.ReservationId, ct);
                await SynchronizeAsync(id, buyerId, ct);
            }

            return Copy<CartResponse, Cart>(result);
        }

        await SynchronizeAsync(id, buyerId, ct);
        return await GetAsync(buyerId, id, ct);
    }

    public async Task<Result<CreateTopUpRequestResponse>> TopUpAsync(
        Guid buyerId, Guid id, CancellationToken ct, Guid? reservationId = null, decimal? expectedTotalInNoor = null)
    {
        var cart = await FindVisibleAsync(id, buyerId, ct);
        if (cart is null)
        {
            return Result<CreateTopUpRequestResponse>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound);
        }

        if (cart.FactsSelection is not null || expectedTotalInNoor.HasValue)
        {
            return await store.CreateTopUpAsync(id, buyerId, ct, reservationId, expectedTotalInNoor);
        }

        return reservationId.HasValue
            ? await store.CreateTopUpAsync(id, buyerId, ct, reservationId)
            : await store.CreateTopUpAsync(id, buyerId, ct);
    }

    public async Task SynchronizeAsync(Guid id, Guid buyerId, CancellationToken ct)
    {
        var cart = await FindVisibleAsync(id, buyerId, ct);
        if (cart is null || cart.CheckoutBatchId.HasValue || cart.Synchronized ||
            cart.Status is not (CartStatus.Paid or CartStatus.Failed or CartStatus.Expired))
        {
            return;
        }

        var paid = cart.Status == CartStatus.Paid;
        var purchaseIds = paid
            ? cart.Items
                .OrderBy(x => CanonicalItemType(x.ItemType), StringComparer.Ordinal)
                .ThenBy(x => x.ExternalItemId, StringComparer.Ordinal)
                .Select(x => CartPurchaseIds.For(id, x.ExternalItemId).Value)
                .ToArray()
            : null;

        var result = await pricing.TransitionAsync(
            new(cart.ReservationId, cart.BuyerExternalUserId, purchaseIds),
            paid ? "commit" : "release",
            ct);

        await store.RecordSynchronizationAsync(id, buyerId, result.IsSuccess, result.ErrorCode, cart.ReservationId, ct);
    }

    private static string CanonicalItemType(ProductItemType type) => type switch
    {
        ProductItemType.Course => "course",
        ProductItemType.CourseChapter => "course_chapter",
        ProductItemType.Product => "product",
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported cart item type.")
    };

    public async Task ProcessAsync(Cart cart, CancellationToken ct)
    {
        if (cart.Status == CartStatus.Preparing && cart.ExpiresAtUtc > DateTime.UtcNow && cart.FactsSelection is { } selection)
        {
            await PrepareQuoteAsync(cart, selection, ct);
            return;
        }

        if (cart.Status is CartStatus.Preparing or CartStatus.Ready && cart.ExpiresAtUtc <= DateTime.UtcNow)
        {
            await store.FailAsync(cart.Id, cart.BuyerId.Value, true, cart.ReservationId, ct);
        }

        if (cart.Status == CartStatus.AwaitingTopUp && cart.TopUpRequestId is Guid topUpId)
        {
            var topUp = await topUps.GetByIdAsync(new TopUpRequestId(topUpId), ct);
            if (topUp?.Status == TopUpStatus.Confirmed && !topUp.IsExceptionalConfirmation)
            {
                await PurchaseAsync(cart.BuyerId.Value, cart.Id, ct, cart.ReservationId,
                    cart.FactsSelection is null ? null : cart.Total);
            }
            else if (topUp?.IsExceptionalConfirmation == true || topUp?.Status is TopUpStatus.Rejected or TopUpStatus.ManuallyRefunded or TopUpStatus.Unresolved or TopUpStatus.UnderReview)
            {
                await store.FailAsync(cart.Id, cart.BuyerId.Value, false, cart.ReservationId, ct);
            }
        }

        await SynchronizeAsync(cart.Id, cart.BuyerId.Value, ct);
    }

    private async Task<decimal?> ReadReferenceRateOrLogAsync(Cart cart, CancellationToken ct)
    {
        var rate = await PurchaseReferenceRateReader.ReadAsync(settings, ct);
        if (rate is null)
        {
            logger?.LogError(
                "Cart operation blocked because reference rate setting {SettingKey} is missing or invalid. CartId={CartId}, Status={Status}.",
                SystemSettingConstants.Keys.RialToNoor,
                cart.Id,
                cart.Status);
        }

        return rate;
    }

    private async Task<Result<CartResponse>> ResponseAsync(Cart cart, CancellationToken ct)
    {
        var wallet = await wallets.GetByUserIdAsync(cart.BuyerId, cart.ScopeId, ct);
        var balance = wallet?.TotalBalance ?? 0m;
        var shortfall = cart.Status == CartStatus.Ready ? decimal.Ceiling(Math.Max(0, cart.Total - balance)) : 0m;
        var rate = 0m;
        if (shortfall > 0)
        {
            var referenceRate = await ReadReferenceRateOrLogAsync(cart, ct);
            if (referenceRate is null)
            {
                return Result<CartResponse>.Failure(CartErrors.PurchaseUnavailable, CartErrorCodes.Unavailable);
            }

            rate = referenceRate.Value;
        }

        var items = new List<CartItemResponse>();
        foreach (var item in cart.Items)
        {
            var purchase = await purchases.GetByIdAsync(CartPurchaseIds.For(cart.Id, item.ExternalItemId), ct);
            var status = purchase?.Status == CoursePurchaseStatus.NotificationSent
                ? "Completed"
                : cart.Status == CartStatus.Paid
                    ? (item.ItemType == ProductItemType.Product ? "Completed" : "DeliveryPending")
                    : cart.Status is CartStatus.Failed or CartStatus.Expired
                        ? "PurchaseIncomplete"
                        : "NotPurchased";

            items.Add(new(
                item.ExternalItemId,
                item.Title,
                item.PriceInNoor,
                status,
                item.ItemType.ToString(),
                item.ParentExternalId,
                item.Quantity,
                item.LineTotalInNoor));
        }

        var topUp = cart.TopUpRequestId is Guid topUpId
            ? await topUps.GetByIdAsync(new TopUpRequestId(topUpId), ct)
            : null;

        return Result<CartResponse>.Success(new CartResponse(
            cart.Id,
            cart.Status.ToString(),
            cart.CouponCode,
            cart.OriginalTotal,
            cart.ItemDiscountInNoor,
            cart.CouponDiscountInNoor,
            cart.Total,
            balance,
            shortfall,
            shortfall * rate,
            cart.ExpiresAtUtc,
            cart.TopUpRequestId,
            topUp?.Status.ToString(),
            items,
            cart.ShippingAmountInNoor,
            cart.ShippingRuleLabel,
            topUp?.IsUnderReview ?? false,
            topUp?.ReviewCaseId,
            topUp?.ReviewReasonCode,
            topUp?.GatewayResultKind,
            MapShippingOrigin(cart),
            MapShippingAddress(cart),
            cart.ShippingAddress?.Version,
            cart.ReservationId));
    }

    private static ShippingOriginView? MapShippingOrigin(Cart cart)
    {
        if (string.IsNullOrWhiteSpace(cart.ShippingOriginId))
        {
            return null;
        }

        return new ShippingOriginView(cart.ShippingOriginId, cart.ShippingOriginLabel);
    }

    private static MyOrderShippingAddress? MapShippingAddress(Cart cart)
    {
        var address = cart.ShippingAddress;
        return address is null
            ? null
            : new MyOrderShippingAddress(
                address.RecipientName,
                address.RecipientPhone,
                address.Province,
                address.City,
                address.FullAddress,
                address.PostalCode);
    }

    private async Task<Cart?> FindVisibleAsync(Guid id, Guid buyerId, CancellationToken ct)
    {
        var cart = await store.FindAsync(id, buyerId, ct);
        return cart?.ScopeId == FinancialScope.TarheElahi ? cart : null;
    }

    private static Result<T> Copy<T, U>(Result<U> result) => CartFailureCopy.Copy<T>(result);

    private static Result<T> Copy<T>(Result result) => CartFailureCopy.Copy<T>(result);
}
