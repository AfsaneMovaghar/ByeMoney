using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Contracts;

namespace ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;

/// <summary>
/// آداپتور قرارداد I19 برای دریافت اطلاعات خام سبد خرید (بدون محاسبهٔ ارسال) از Strapi.
/// مسیرهای قدیمی <see cref="CartPricingClient"/> و <see cref="BatchReservations"/> تا مرحلهٔ CUTOVER حفظ می‌شوند.
/// </summary>
public sealed class CartFactsClient(HttpClient http) : ICartFactsClient
{
    private const string PreviewPath = "api/integrations/byemoney/v1/cart-facts/preview";
    private const string SinglePreparePath = "api/integrations/byemoney/v1/carts/facts/prepare";
    private const string BatchPreparePath = "api/integrations/byemoney/v1/cart-reservations/facts/prepare";
    private const int MaxExternalIdLength = 100;
    private const int MaxCouponCodeLength = 100;

    private static readonly JsonSerializerOptions WireJsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower, allowIntegerValues: false) }
    };

    public async Task<Result<CartFactsPreviewResponse>> PreviewAsync(
        CartFactsPreviewRequest request,
        CancellationToken ct)
    {
        var normalizedCoupon = NormalizeCouponCode(request.CouponCode);
        if (!ValidateRequestItems(request.BuyerExternalUserId, request.Items)
            || !IsValidCouponCode(normalizedCoupon))
        {
            return Result<CartFactsPreviewResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
        }

        var wireRequest = new TarhElahiCartFactsPreviewRequest(
            request.BuyerExternalUserId.Trim(),
            ToWireItems(request.Items),
            normalizedCoupon);

        try
        {
            using var response = await http.PostAsJsonAsync(PreviewPath, wireRequest, ct);
            if (!response.IsSuccessStatusCode)
            {
                return await BatchFailureAsync<CartFactsPreviewResponse>(response, ct);
            }

            var wire = await response.Content.ReadFromJsonAsync<TarhElahiCartFactsPreviewResponse>(WireJsonOptions, ct);
            var mapped = wire is null ? null : MapPreviewResponse(wire);
            return mapped is null
                ? Result<CartFactsPreviewResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid)
                : Result<CartFactsPreviewResponse>.Success(mapped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return Result<CartFactsPreviewResponse>.Failure(CartErrors.Unavailable, CartErrorCodes.BatchUnavailable);
        }
    }

    public async Task<Result<CartFactsPrepareResponse>> PrepareSingleAsync(
        CartFactsPrepareRequest request,
        CancellationToken ct)
    {
        var normalizedCoupon = NormalizeCouponCode(request.CouponCode);
        if (request.CartId == Guid.Empty
            || !ValidateRequestItems(request.BuyerExternalUserId, request.Items)
            || !IsValidCouponCode(normalizedCoupon)
            || (request.ExpiresAtUtc.HasValue && request.ExpiresAtUtc.Value.Kind != DateTimeKind.Utc))
        {
            return Result<CartFactsPrepareResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
        }

        var wireRequest = new TarhElahiCartFactsPrepareRequest(
            request.CartId,
            request.BuyerExternalUserId.Trim(),
            ToWireItems(request.Items),
            normalizedCoupon,
            request.ExpiresAtUtc);

        try
        {
            using var response = await http.PostAsJsonAsync(SinglePreparePath, wireRequest, ct);
            if (!response.IsSuccessStatusCode)
            {
                return await SingleFailureAsync<CartFactsPrepareResponse>(response, ct);
            }

            var wire = await response.Content.ReadFromJsonAsync<TarhElahiCartFactsPrepareResponse>(WireJsonOptions, ct);
            var mapped = wire is null ? null : MapSinglePrepareResponse(wire, request, normalizedCoupon);
            return mapped is null
                ? Result<CartFactsPrepareResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid)
                : Result<CartFactsPrepareResponse>.Success(mapped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return Result<CartFactsPrepareResponse>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
        }
    }

    public async Task<Result<BatchCartFactsPrepareResponse>> PrepareBatchAsync(
        BatchCartFactsPrepareRequest request,
        CancellationToken ct)
    {
        var normalizedCoupon = NormalizeCouponCode(request.CouponCode);
        if (request.ReservationSetId == Guid.Empty
            || !ValidateRequestItems(request.BuyerExternalUserId, request.Items)
            || !IsValidCouponCode(normalizedCoupon)
            || request.ExpiresAtUtc.Kind != DateTimeKind.Utc)
        {
            return Result<BatchCartFactsPrepareResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
        }

        var wireRequest = new TarhElahiBatchCartFactsPrepareRequest(
            request.ReservationSetId,
            request.BuyerExternalUserId.Trim(),
            ToWireItems(request.Items),
            normalizedCoupon,
            request.ExpiresAtUtc);

        try
        {
            using var response = await http.PostAsJsonAsync(BatchPreparePath, wireRequest, ct);
            if (!response.IsSuccessStatusCode)
            {
                return await BatchFailureAsync<BatchCartFactsPrepareResponse>(response, ct);
            }

            var wire = await response.Content.ReadFromJsonAsync<TarhElahiBatchCartFactsPrepareResponse>(WireJsonOptions, ct);
            var mapped = wire is null ? null : MapBatchPrepareResponse(wire, request, normalizedCoupon);
            return mapped is null
                ? Result<BatchCartFactsPrepareResponse>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid)
                : Result<BatchCartFactsPrepareResponse>.Success(mapped);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            return Result<BatchCartFactsPrepareResponse>.Failure(CartErrors.Unavailable, CartErrorCodes.BatchUnavailable);
        }
    }

    private static bool ValidateRequestItems(string? buyerExternalUserId, IReadOnlyList<CartItemInput>? items)
    {
        if (string.IsNullOrWhiteSpace(buyerExternalUserId)
            || buyerExternalUserId.Trim().Length > MaxExternalIdLength
            || items is null
            || items.Count is < 1 or > 100)
        {
            return false;
        }

        var seen = new HashSet<(ProductItemType, string)>();
        foreach (var item in items)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.ExternalId) || item.Quantity < 1)
            {
                return false;
            }

            var externalId = item.ExternalId.Trim();
            if (externalId.Length > MaxExternalIdLength)
            {
                return false;
            }

            if (item.Type == ProductItemType.Product && externalId.All(char.IsAsciiDigit))
            {
                return false;
            }

            if (item.Type is ProductItemType.Course or ProductItemType.CourseChapter && item.Quantity != 1)
            {
                return false;
            }

            if (!Enum.IsDefined(item.Type) || !seen.Add((item.Type, externalId)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsValidCouponCode(string? normalizedCoupon) =>
        normalizedCoupon is null || normalizedCoupon.Length <= MaxCouponCodeLength;

    private static string? NormalizeCouponCode(string? couponCode) =>
        string.IsNullOrWhiteSpace(couponCode) ? null : couponCode.Trim().ToUpperInvariant();

    private static TarhElahiCartFactsItemRequest[] ToWireItems(IReadOnlyList<CartItemInput> items) =>
        items
            .Select(item => new TarhElahiCartFactsItemRequest(
                ToWireType(item.Type),
                item.ExternalId.Trim(),
                item.Quantity))
            .ToArray();

    private static string ToWireType(ProductItemType type) => type switch
    {
        ProductItemType.CourseChapter => "course_chapter",
        ProductItemType.Product => "product",
        _ => "course"
    };

    private static CartFactsPreviewResponse? MapPreviewResponse(TarhElahiCartFactsPreviewResponse wire)
    {
        if (!string.Equals(wire.ContractVersion, CartFactsContracts.SingleContractVersion, StringComparison.Ordinal))
        {
            return null;
        }

        if (wire.Route is not (CartFactsContracts.RouteCart or CartFactsContracts.RouteBatch))
        {
            return null;
        }

        var groups = MapGroups(wire.Groups, requireReservationIds: false);
        if (groups is null)
        {
            return null;
        }

        var physicalGroupCount = groups.Count(g => g.ShippingOriginId is not null);
        if (wire.Route == CartFactsContracts.RouteBatch && physicalGroupCount < 2)
        {
            return null;
        }

        if (wire.Route == CartFactsContracts.RouteCart && physicalGroupCount > 1)
        {
            return null;
        }

        var totals = MapAndVerifyAggregateTotals(groups, wire.Totals);
        if (totals is null)
        {
            return null;
        }

        var hasPhysical = physicalGroupCount > 0;
        if (!TryMapDeliveryContext(
                hasPhysical,
                isPreview: true,
                wire.AddressVersion,
                wire.AddressSnapshot,
                wire.DestinationCityCode,
                out var addressVersion,
                out var addressSnapshot,
                out var destinationCityCode))
        {
            return null;
        }

        return new CartFactsPreviewResponse(
            wire.ContractVersion!,
            wire.Route,
            NormalizeCouponCode(wire.CouponCode),
            addressVersion,
            addressSnapshot,
            destinationCityCode,
            groups,
            totals);
    }

    private static CartFactsPrepareResponse? MapSinglePrepareResponse(
        TarhElahiCartFactsPrepareResponse wire,
        CartFactsPrepareRequest request,
        string? normalizedCoupon)
    {
        if (!string.Equals(wire.ContractVersion, CartFactsContracts.SingleContractVersion, StringComparison.Ordinal))
        {
            return null;
        }

        if (wire.CartId != request.CartId
            || wire.ReservationId != wire.CartId
            || !string.Equals(wire.BuyerExternalUserId?.Trim(), request.BuyerExternalUserId.Trim(), StringComparison.Ordinal)
            || wire.State is not (CartFactsContracts.StateReserved or CartFactsContracts.StateCommitted)
            || !TryReadUtcTimestamp(wire.ExpiresAtUtc, out var expiresAtUtc)
            || !string.Equals(NormalizeCouponCode(wire.CouponCode), normalizedCoupon, StringComparison.Ordinal))
        {
            return null;
        }

        var items = MapLines(wire.Items);
        if (items is null || HasDuplicateKeys(items) || !MatchesRequestedItems(request.Items, items))
        {
            return null;
        }

        var totals = MapAndVerifyLineTotals(items, wire.Totals);
        if (totals is null)
        {
            return null;
        }

        var hasPhysical = items.Any(item => item.Type == ProductItemType.Product);
        var originId = NormalizeOptionalText(wire.ShippingOriginId);
        var originLabel = NormalizeOptionalText(wire.ShippingOriginLabel);
        if (hasPhysical)
        {
            if (originId is null
                || originId.Length > Cart.ShippingOriginIdMaxLength
                || (originLabel is not null && originLabel.Length > Cart.ShippingOriginLabelMaxLength))
            {
                return null;
            }
        }
        else if (originId is not null || originLabel is not null)
        {
            return null;
        }

        if (!TryMapDeliveryContext(
                hasPhysical,
                isPreview: false,
                wire.AddressVersion,
                wire.AddressSnapshot,
                wire.DestinationCityCode,
                out var addressVersion,
                out var addressSnapshot,
                out var destinationCityCode))
        {
            return null;
        }

        return new CartFactsPrepareResponse(
            wire.ContractVersion!,
            wire.CartId,
            wire.ReservationId,
            wire.BuyerExternalUserId!.Trim(),
            wire.State,
            expiresAtUtc,
            NormalizeCouponCode(wire.CouponCode),
            addressVersion,
            addressSnapshot,
            destinationCityCode,
            originId,
            originLabel,
            items,
            totals);
    }

    private static BatchCartFactsPrepareResponse? MapBatchPrepareResponse(
        TarhElahiBatchCartFactsPrepareResponse wire,
        BatchCartFactsPrepareRequest request,
        string? normalizedCoupon)
    {
        if (!string.Equals(wire.ContractVersion, CartFactsContracts.BatchContractVersion, StringComparison.Ordinal))
        {
            return null;
        }

        if (wire.ReservationSetId != request.ReservationSetId
            || wire.QuoteVersion == Guid.Empty
            || !string.Equals(wire.BuyerExternalUserId?.Trim(), request.BuyerExternalUserId.Trim(), StringComparison.Ordinal)
            || wire.State is not (CartFactsContracts.StateReserved or CartFactsContracts.StateCommitted)
            || !TryReadUtcTimestamp(wire.ExpiresAtUtc, out var expiresAtUtc)
            || !string.Equals(NormalizeCouponCode(wire.CouponCode), normalizedCoupon, StringComparison.Ordinal))
        {
            return null;
        }

        var groups = MapGroups(wire.Groups, requireReservationIds: true);
        if (groups is null || groups.Count(g => g.ShippingOriginId is not null) < 2)
        {
            return null;
        }

        var allItems = groups.SelectMany(g => g.Items).ToArray();
        if (HasDuplicateKeys(allItems) || !MatchesRequestedItems(request.Items, allItems))
        {
            return null;
        }

        var totals = MapAndVerifyAggregateTotals(groups, wire.Totals);
        if (totals is null)
        {
            return null;
        }

        if (!TryMapDeliveryContext(
                hasPhysical: true,
                isPreview: false,
                wire.AddressVersion,
                wire.AddressSnapshot,
                wire.DestinationCityCode,
                out var addressVersion,
                out var addressSnapshot,
                out var destinationCityCode))
        {
            return null;
        }

        return new BatchCartFactsPrepareResponse(
            wire.ContractVersion!,
            wire.ReservationSetId,
            wire.BuyerExternalUserId!.Trim(),
            wire.State,
            wire.QuoteVersion,
            expiresAtUtc,
            NormalizeCouponCode(wire.CouponCode),
            addressVersion,
            addressSnapshot,
            destinationCityCode,
            groups,
            totals);
    }

    private static bool MatchesRequestedItems(
        IReadOnlyList<CartItemInput> requested,
        IReadOnlyList<CartFactsLine> returned)
    {
        if (requested.Count != returned.Count)
        {
            return false;
        }

        var expected = requested.ToDictionary(
            item => (item.Type, item.ExternalId.Trim()),
            item => item.Quantity);

        foreach (var line in returned)
        {
            if (!expected.TryGetValue((line.Type, line.ExternalId), out var expectedQuantity)
                || expectedQuantity != line.Quantity)
            {
                return false;
            }
        }

        return true;
    }

    private static CartFactsGroup[]? MapGroups(
        IReadOnlyList<TarhElahiCartFactsGroup>? wireGroups,
        bool requireReservationIds)
    {
        if (wireGroups is null || wireGroups.Count == 0)
        {
            return null;
        }

        var result = new CartFactsGroup[wireGroups.Count];
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        var seenReservationIds = new HashSet<Guid>();

        for (var i = 0; i < wireGroups.Count; i++)
        {
            var wireGroup = wireGroups[i];
            if (wireGroup is null || string.IsNullOrWhiteSpace(wireGroup.GroupKey))
            {
                return null;
            }

            var groupKey = wireGroup.GroupKey.Trim();
            if (!seenKeys.Add(groupKey))
            {
                return null;
            }

            if (requireReservationIds)
            {
                if (wireGroup.ReservationId is not Guid reservationId
                    || reservationId == Guid.Empty
                    || !seenReservationIds.Add(reservationId))
                {
                    return null;
                }
            }
            else if (wireGroup.ReservationId.HasValue)
            {
                return null;
            }

            var items = MapLines(wireGroup.Items);
            if (items is null || HasDuplicateKeys(items))
            {
                return null;
            }

            var totals = MapAndVerifyLineTotals(items, wireGroup.Totals);
            if (totals is null)
            {
                return null;
            }

            var hasPhysical = items.Any(x => x.Type == ProductItemType.Product);
            var originId = NormalizeOptionalText(wireGroup.ShippingOriginId);
            var originLabel = NormalizeOptionalText(wireGroup.ShippingOriginLabel);

            if (hasPhysical)
            {
                if (items.Any(x => x.Type != ProductItemType.Product)
                    || originId is null
                    || originId.Length > Cart.ShippingOriginIdMaxLength
                    || (originLabel is not null && originLabel.Length > Cart.ShippingOriginLabelMaxLength)
                    || !string.Equals(groupKey, CartFactsContracts.OriginGroupKey(originId), StringComparison.Ordinal))
                {
                    return null;
                }
            }
            else
            {
                if (!string.Equals(groupKey, CartFactsContracts.DigitalGroupKey, StringComparison.Ordinal)
                    || originId is not null
                    || originLabel is not null)
                {
                    return null;
                }
            }

            result[i] = new CartFactsGroup(
                groupKey,
                wireGroup.ReservationId,
                originId,
                originLabel,
                items,
                totals);
        }

        return result;
    }

    private static CartFactsLine[]? MapLines(IReadOnlyList<TarhElahiCartFactsLine>? wireLines)
    {
        if (wireLines is null || wireLines.Count == 0)
        {
            return null;
        }

        var result = new CartFactsLine[wireLines.Count];
        for (var i = 0; i < wireLines.Count; i++)
        {
            var wire = wireLines[i];
            if (wire is null
                || string.IsNullOrWhiteSpace(wire.ExternalId)
                || string.IsNullOrWhiteSpace(wire.Title)
                || !HasValidCatalogShape(wire))
            {
                return null;
            }

            if (!IsWholeNonNegativeNoor(wire.BasePriceInNoor)
                || !IsWholeNonNegativeNoor(wire.ItemDiscountInNoor)
                || !IsWholeNonNegativeNoor(wire.CouponDiscountInNoor)
                || !IsWholeNonNegativeNoor(wire.NetAmountInNoor))
            {
                return null;
            }

            decimal lineGross;
            try
            {
                lineGross = checked(wire.BasePriceInNoor * wire.Quantity);
            }
            catch (OverflowException)
            {
                return null;
            }

            var expectedNet = lineGross - wire.ItemDiscountInNoor - wire.CouponDiscountInNoor;
            if (expectedNet != wire.NetAmountInNoor)
            {
                return null;
            }

            CartFactsParcel? parcel = null;
            if (wire.Type == ProductItemType.Product)
            {
                parcel = MapParcel(wire.Parcel);
                if (parcel is null)
                {
                    return null;
                }
            }
            else if (wire.Parcel is not null)
            {
                return null;
            }

            if (!TryMapSupplyCost(
                    wire.UnitSupplyCostAmount,
                    wire.UnitSupplyCostCurrency,
                    out var supplyAmount,
                    out var supplyCurrency))
            {
                return null;
            }

            result[i] = new CartFactsLine(
                wire.Type,
                wire.ExternalId.Trim(),
                NormalizeOptionalText(wire.ParentExternalId),
                wire.Title.Trim(),
                wire.Quantity,
                wire.BasePriceInNoor,
                wire.ItemDiscountInNoor,
                wire.CouponDiscountInNoor,
                wire.NetAmountInNoor,
                supplyAmount,
                supplyCurrency,
                parcel);
        }

        return result;
    }

    private static bool TryMapSupplyCost(
        decimal? rawAmount,
        string? rawCurrency,
        out decimal? amount,
        out string? currency)
    {
        if (rawAmount is null)
        {
            amount = null;
            currency = null;
            return true;
        }

        if (rawAmount < 0m)
        {
            amount = null;
            currency = null;
            return false;
        }

        var normalizedCurrency = string.IsNullOrWhiteSpace(rawCurrency)
            ? "IRR"
            : rawCurrency.Trim().ToUpperInvariant();
        if (!string.Equals(normalizedCurrency, "IRR", StringComparison.Ordinal))
        {
            amount = null;
            currency = null;
            return false;
        }

        amount = rawAmount;
        currency = "IRR";
        return true;
    }

    private static CartFactsParcel? MapParcel(TarhElahiCartFactsParcel? parcel)
    {
        if (parcel is null
            || parcel.WeightGrams is not int weightGrams || weightGrams < 1
            || parcel.LengthCm is not int lengthCm || lengthCm < 1
            || parcel.WidthCm is not int widthCm || widthCm < 1
            || parcel.HeightCm is not int heightCm || heightCm < 1
            || parcel.IsFragile is not bool isFragile
            || parcel.BoxTypeId is not int boxTypeId
            || boxTypeId < ParcelFacts.MinBoxTypeId
            || boxTypeId > ParcelFacts.MaxBoxTypeId)
        {
            return null;
        }

        return new CartFactsParcel(
            weightGrams,
            lengthCm,
            widthCm,
            heightCm,
            isFragile,
            boxTypeId);
    }

    private static CartFactsGoodsTotals? MapAndVerifyLineTotals(
        IReadOnlyList<CartFactsLine> lines,
        TarhElahiCartFactsGoodsTotals? wire)
    {
        if (wire is null
            || !IsWholeNonNegativeNoor(wire.OriginalTotalInNoor)
            || !IsWholeNonNegativeNoor(wire.ItemDiscountInNoor)
            || !IsWholeNonNegativeNoor(wire.CouponDiscountInNoor)
            || !IsWholeNonNegativeNoor(wire.GoodsSubtotalAfterItemDiscountInNoor)
            || !IsWholeNonNegativeNoor(wire.NetTotalInNoor))
        {
            return null;
        }

        var original = lines.Sum(x => x.BasePriceInNoor * x.Quantity);
        var itemDiscount = lines.Sum(x => x.ItemDiscountInNoor);
        var couponDiscount = lines.Sum(x => x.CouponDiscountInNoor);
        var subtotalAfterItemDiscount = original - itemDiscount;
        var netTotal = subtotalAfterItemDiscount - couponDiscount;

        if (wire.OriginalTotalInNoor != original
            || wire.ItemDiscountInNoor != itemDiscount
            || wire.CouponDiscountInNoor != couponDiscount
            || wire.GoodsSubtotalAfterItemDiscountInNoor != subtotalAfterItemDiscount
            || wire.NetTotalInNoor != netTotal)
        {
            return null;
        }

        return new CartFactsGoodsTotals(
            wire.OriginalTotalInNoor,
            wire.ItemDiscountInNoor,
            wire.CouponDiscountInNoor,
            wire.GoodsSubtotalAfterItemDiscountInNoor,
            wire.NetTotalInNoor);
    }

    private static CartFactsGoodsTotals? MapAndVerifyAggregateTotals(
        IReadOnlyList<CartFactsGroup> groups,
        TarhElahiCartFactsGoodsTotals? wire)
    {
        if (wire is null
            || !IsWholeNonNegativeNoor(wire.OriginalTotalInNoor)
            || !IsWholeNonNegativeNoor(wire.ItemDiscountInNoor)
            || !IsWholeNonNegativeNoor(wire.CouponDiscountInNoor)
            || !IsWholeNonNegativeNoor(wire.GoodsSubtotalAfterItemDiscountInNoor)
            || !IsWholeNonNegativeNoor(wire.NetTotalInNoor))
        {
            return null;
        }

        var original = groups.Sum(g => g.Totals.OriginalTotalInNoor);
        var itemDiscount = groups.Sum(g => g.Totals.ItemDiscountInNoor);
        var couponDiscount = groups.Sum(g => g.Totals.CouponDiscountInNoor);
        var subtotalAfterItemDiscount = groups.Sum(g => g.Totals.GoodsSubtotalAfterItemDiscountInNoor);
        var netTotal = groups.Sum(g => g.Totals.NetTotalInNoor);

        if (wire.OriginalTotalInNoor != original
            || wire.ItemDiscountInNoor != itemDiscount
            || wire.CouponDiscountInNoor != couponDiscount
            || wire.GoodsSubtotalAfterItemDiscountInNoor != subtotalAfterItemDiscount
            || wire.NetTotalInNoor != netTotal)
        {
            return null;
        }

        return new CartFactsGoodsTotals(
            wire.OriginalTotalInNoor,
            wire.ItemDiscountInNoor,
            wire.CouponDiscountInNoor,
            wire.GoodsSubtotalAfterItemDiscountInNoor,
            wire.NetTotalInNoor);
    }

    private static bool TryMapDeliveryContext(
        bool hasPhysical,
        bool isPreview,
        string? rawAddressVersion,
        TarhElahiCartAddressSnapshot? rawSnapshot,
        string? rawDestinationCityCode,
        out string? addressVersion,
        out ShippingAddress? addressSnapshot,
        out string? destinationCityCode)
    {
        if (!hasPhysical)
        {
            if (rawSnapshot is not null || NormalizeOptionalText(rawDestinationCityCode) is not null)
            {
                addressVersion = null;
                addressSnapshot = null;
                destinationCityCode = null;
                return false;
            }

            addressVersion = NormalizeOptionalText(rawAddressVersion);
            addressSnapshot = null;
            destinationCityCode = null;
            return true;
        }

        addressVersion = NormalizeOptionalText(rawAddressVersion);
        destinationCityCode = NormalizeOptionalText(rawDestinationCityCode);

        // در preview، Strapi برای کاربر دارای پروفایل ناقص یا بدون cityLink پاسخ 200 با مقادیر null می‌فرستد.
        if (isPreview && rawSnapshot is null)
        {
            if (addressVersion is not null || destinationCityCode is not null)
            {
                addressSnapshot = null;
                return false;
            }

            addressSnapshot = null;
            return true;
        }

        if (rawSnapshot is null)
        {
            addressSnapshot = null;
            return false;
        }

        if (!isPreview && (addressVersion is null || destinationCityCode is null))
        {
            addressSnapshot = null;
            return false;
        }

        var cityDocumentId = NormalizeOptionalText(rawSnapshot.CityDocumentId);
        if (cityDocumentId is null)
        {
            addressSnapshot = null;
            return false;
        }

        var candidate = new ShippingAddress(
            addressVersion ?? string.Empty,
            rawSnapshot.Province?.Trim() ?? string.Empty,
            rawSnapshot.City?.Trim() ?? string.Empty,
            NormalizeOptionalText(rawSnapshot.PostalCode),
            rawSnapshot.FullAddress?.Trim() ?? string.Empty,
            rawSnapshot.RecipientName?.Trim() ?? string.Empty,
            rawSnapshot.RecipientPhone?.Trim() ?? string.Empty,
            cityDocumentId);

        if (isPreview && addressVersion is null)
        {
            addressSnapshot = candidate;
            return true;
        }

        if (!candidate.IsValid())
        {
            addressSnapshot = null;
            return false;
        }

        addressSnapshot = candidate;
        return true;
    }

    private static bool HasValidCatalogShape(TarhElahiCartFactsLine item) => item.Type switch
    {
        ProductItemType.CourseChapter => !string.IsNullOrWhiteSpace(item.ParentExternalId) && item.Quantity == 1,
        ProductItemType.Course => item.ParentExternalId is null && item.Quantity == 1,
        ProductItemType.Product =>
            ProductParentRule.IsValid((item.ExternalId ?? string.Empty).Trim(), item.ParentExternalId?.Trim())
            && item.Quantity >= 1,
        _ => false
    };

    private static bool HasDuplicateKeys(IReadOnlyList<CartFactsLine> lines)
    {
        var seen = new HashSet<(ProductItemType, string)>();
        foreach (var line in lines)
        {
            if (!seen.Add((line.Type, line.ExternalId)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryReadUtcTimestamp(DateTimeOffset? value, out DateTime utcDateTime)
    {
        if (value is DateTimeOffset dto && dto.Offset == TimeSpan.Zero)
        {
            utcDateTime = DateTime.SpecifyKind(dto.UtcDateTime, DateTimeKind.Utc);
            return true;
        }

        utcDateTime = default;
        return false;
    }

    private static bool IsWholeNonNegativeNoor(decimal value) =>
        value >= 0m
        && value <= ShippingOriginSetting.MaxWholeNoorAmount
        && decimal.Truncate(value) == value;

    private static string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static async Task<Result<T>> SingleFailureAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return Result<T>.Failure(ApplicationErrors.Cart_ServiceUnauthorized, CartErrorCodes.ServiceUnauthorized);
        }

        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            var body = await ReadJsonAsync<TarhElahiCartErrorResponse>(response, ct);
            var stock = StockLine(body?.LineError);
            if (stock is not null)
            {
                return CartStockFailure<T>.Create(stock);
            }

            var reason = NormalizeOptionalText(body?.Reason);
            var parcel = ParcelGapLine(body?.LineError);
            if (parcel is not null && !string.IsNullOrWhiteSpace(body?.Error))
            {
                return CartConflictLineFailure<T>.Create(body.Error.Trim(), parcel, reason);
            }

            if (!string.IsNullOrWhiteSpace(body?.Error))
            {
                var line = ConflictLine(body.LineError);
                return line is not null
                    ? CartConflictLineFailure<T>.Create(body.Error.Trim(), line, reason)
                    : reason is not null
                        ? CartConflictReasonFailure<T>.Create(body.Error.Trim(), reason)
                        : Result<T>.Conflict(body.Error.Trim(), CartErrorCodes.Conflict);
            }
        }

        return response.StatusCode switch
        {
            HttpStatusCode.BadRequest => Result<T>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid),
            HttpStatusCode.Conflict or HttpStatusCode.NotFound => Result<T>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict),
            _ => Result<T>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable)
        };
    }

    private static async Task<Result<T>> BatchFailureAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        if (response.StatusCode == HttpStatusCode.Unauthorized)
        {
            return Result<T>.Failure(ApplicationErrors.Cart_ServiceUnauthorized, CartErrorCodes.ServiceUnauthorized);
        }

        if ((int)response.StatusCode is 400 or 404 or 409 or 503)
        {
            var error = await ReadJsonAsync<BatchError>(response, ct);
            if (error?.Code is "BATCH_INVALID" or "BATCH_CONFLICT" or "BATCH_NOT_FOUND"
                or CartErrorCodes.RouteChanged or "QUOTE_CHANGED" or "RESERVATION_EXPIRED"
                or "STOCK_UNAVAILABLE" or "ITEM_UNAVAILABLE" or "ORIGIN_INVALID"
                or "ADDRESS_CHANGED" or "COUPON_INVALID" or "BATCH_UNAVAILABLE")
            {
                var status = response.StatusCode switch
                {
                    HttpStatusCode.NotFound => ResultStatus.NotFound,
                    HttpStatusCode.Conflict => ResultStatus.Conflict,
                    _ => ResultStatus.Failure
                };
                return CartFactsBatchFailure<T>.Create(error, status);
            }
        }

        return response.StatusCode switch
        {
            HttpStatusCode.BadRequest => Result<T>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid),
            HttpStatusCode.NotFound => Result<T>.NotFound(CartErrors.NotFound, CartErrorCodes.NotFound),
            HttpStatusCode.Conflict => Result<T>.Conflict(CartErrors.Conflict, CartErrorCodes.BatchConflict),
            _ => Result<T>.Failure(CartErrors.Unavailable, CartErrorCodes.BatchUnavailable)
        };
    }

    private static async Task<T?> ReadJsonAsync<T>(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(WireJsonOptions, ct);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static CartLineError? StockLine(TarhElahiCartLineError? line)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ExternalId) || line.AvailableQuantity < 0)
        {
            return null;
        }

        var isStockReason = line.Reason == CartStockReasons.OutOfStock
            || (line.Reason == CartStockReasons.InsufficientStock && line.AvailableQuantity is not null);
        return isStockReason
            ? new CartLineError(line.ExternalId.Trim(), line.Reason!, line.AvailableQuantity)
            : null;
    }

    private static CartLineError? ParcelGapLine(TarhElahiCartLineError? line)
    {
        if (line is null
            || string.IsNullOrWhiteSpace(line.ExternalId)
            || string.IsNullOrWhiteSpace(line.Type)
            || line.Quantity is not int quantity
            || quantity < 1
            || !CartParcelReasons.IsParcelGap(line.Reason))
        {
            return null;
        }

        return new CartLineError(line.ExternalId.Trim(), line.Reason!, Type: line.Type.Trim(), Quantity: quantity);
    }

    private static CartLineError? ConflictLine(TarhElahiCartLineError? line)
    {
        if (line is null || string.IsNullOrWhiteSpace(line.ExternalId) || string.IsNullOrWhiteSpace(line.Reason))
        {
            return null;
        }

        var type = NormalizeOptionalText(line.Type);
        var quantity = line.Quantity is int q && q >= 1 ? q : (int?)null;
        return new CartLineError(line.ExternalId.Trim(), line.Reason.Trim(), Type: type, Quantity: quantity);
    }
}
