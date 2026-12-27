using System.Globalization;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Services;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

// مسیر جدید تا زمان CUTOVER فقط با تنظیم صریح فعال می‌شود.
public sealed record ShippingFactsOptions(bool Enabled = false);

public sealed class FactsCheckoutPricing(
    ICartFactsClient facts,
    ShippingQuoteService shipping,
    IShippingOriginStore origins,
    ISystemSettingRepository settings,
    ILogger<FactsCheckoutPricing> logger)
{
    public async Task<Result<CartQuote>> PrepareSingleAsync(Cart cart, IReadOnlyList<CartItemInput> items, CancellationToken ct)
    {
        var result = await facts.PrepareSingleAsync(new(cart.ReservationId, cart.BuyerExternalUserId,
            items, cart.CouponCode, cart.ExpiresAtUtc), ct);
        if (result.IsFailure)
        {
            return CartFailureCopy.Copy<CartQuote>(result);
        }

        var raw = result.Value;
        if (raw.State != CartFactsContracts.StateReserved || raw.ExpiresAtUtc < cart.ExpiresAtUtc ||
            raw.ExpiresAtUtc <= DateTime.UtcNow)
        {
            return Result<CartQuote>.Conflict(CartErrors.Conflict, CartErrorCodes.Conflict);
        }

        var (origin, setting, region) = await ReadOriginAsync(raw.ShippingOriginId, includeRegion: true, ct);
        if (origin is not null && ValidateRegion(origin, region) is { } regionError)
        {
            return regionError;
        }

        var rate = await ReadRateAsync(raw.Items, ct);
        if (rate is null)
        {
            return Result<CartQuote>.Failure(CartErrors.Unavailable, CartErrorCodes.Unavailable);
        }

        var price = await shipping.QuoteSinglePrepareAsync(raw, origin, setting, ct, rate);
        if (price.IsFailure)
        {
            return CartFailureCopy.Copy<CartQuote>(price);
        }

        var lines = MapItems(raw.Items, rate.Value);
        if (lines is null)
        {
            return Result<CartQuote>.Failure(CartErrors.Invalid, CartErrorCodes.Invalid);
        }

        var quote = price.Value;
        CartShippingSnapshot? snapshot = null;
        if (quote.IsPhysical)
        {
            var built = BuildSnapshot(raw.DestinationCityCode, origin!, region, setting!, quote);
            if (built.IsFailure)
            {
                return CartFailureCopy.Copy<CartQuote>(built);
            }

            snapshot = built.Value;
        }

        LogFallback(cart.ReservationId, quote);
        return Result<CartQuote>.Success(new CartQuote(raw.ReservationId, raw.BuyerExternalUserId, raw.CouponCode,
            lines, raw.Totals.OriginalTotalInNoor, raw.Totals.ItemDiscountInNoor, raw.Totals.CouponDiscountInNoor,
            quote.ShippingAmountInNoor, quote.IsPhysical ? quote.RuleLabel : null, quote.PayableTotalInNoor,
            raw.AddressSnapshot, raw.ShippingOriginId, origin?.DisplayName, ShippingOriginCityId: null,
            quote.IsPhysical ? quote.PackagingAmountInNoor : null, quote.EstimatedCarrierCostIrr,
            setting?.PackagingMode == ShippingPackagingMode.Postex, snapshot));
    }

    public async Task<BatchPreview> PreviewAsync(CheckoutBatch batch, CancellationToken ct)
    {
        var result = await facts.PreviewAsync(new(batch.BuyerExternalUserId, batch.Selection, batch.CouponCode), ct);
        var raw = Require(result, batch.Id);
        var selected = raw.Groups.SelectMany(x => x.Items)
            .Select(x => new CartItemInput(x.ExternalId, x.Type, x.Quantity))
            .OrderBy(x => x.Type).ThenBy(x => x.ExternalId, StringComparer.Ordinal);
        if (!selected.SequenceEqual(batch.Selection.OrderBy(x => x.Type).ThenBy(x => x.ExternalId, StringComparer.Ordinal)) ||
            raw.CouponCode != batch.CouponCode)
        {
            throw Invalid(batch.Id);
        }

        decimal? rate = null;
        var rateLoaded = false;
        var groups = new List<BatchGroup>();
        foreach (var group in raw.Groups)
        {
            var (origin, setting, region) = await ReadOriginAsync(group.ShippingOriginId, includeRegion: true, ct);
            if (origin is not null && ValidateRegion(origin, region) is { } regionError)
            {
                Require(regionError, batch.Id);
            }

            if (!rateLoaded && setting is { CostMode: ShippingCostMode.Postex } or { PackagingMode: ShippingPackagingMode.Postex })
            {
                rate = await PurchaseReferenceRateReader.ReadAsync(settings, ct);
                rateLoaded = true;
            }

            var quote = Require(await shipping.QuoteGroupAsync(group, origin, setting, raw.DestinationCityCode, ct, rate), batch.Id);
            groups.Add(MapGroup(group, quote, origin));
        }

        return new(raw.Route, MakeQuote(raw.CouponCode, raw.AddressVersion, groups));
    }

    public async Task<ReservedBatch> PrepareBatchAsync(CheckoutBatch batch, CancellationToken ct)
    {
        var result = await facts.PrepareBatchAsync(new(batch.Id, batch.BuyerExternalUserId,
            batch.Selection, batch.CouponCode, batch.ExpiresAtUtc), ct);
        var raw = Require(result, batch.Id);
        if (raw.State != CartFactsContracts.StateReserved || raw.AddressSnapshot is null || raw.AddressVersion is null ||
            raw.ExpiresAtUtc <= DateTime.UtcNow)
        {
            throw Invalid(batch.Id);
        }

        var groups = new List<BatchGroup>();
        var details = new List<GroupFacts>();
        var rate = await ReadRateAsync(raw.Groups.SelectMany(x => x.Items).ToArray(), ct)
            ?? throw new InvalidOperationException(CartErrorCodes.BatchUnavailable);
        foreach (var group in raw.Groups)
        {
            var (origin, setting, region) = await ReadOriginAsync(group.ShippingOriginId, includeRegion: true, ct);
            if (origin is not null && ValidateRegion(origin, region) is { } regionError)
            {
                Require(regionError, batch.Id);
            }

            var quote = Require(await shipping.QuoteGroupAsync(group, origin, setting, raw.DestinationCityCode, ct, rate), batch.Id);
            var lines = MapItems(group.Items, rate) ?? throw Invalid(batch.Id);
            CartShippingSnapshot? snapshot = null;
            if (quote.IsPhysical)
            {
                snapshot = Require(BuildSnapshot(raw.DestinationCityCode, origin!, region, setting!, quote), batch.Id);
            }

            groups.Add(MapGroup(group, quote, origin));
            details.Add(new(group.GroupKey, group.ReservationId ?? throw Invalid(batch.Id),
                ShippingOriginCityId: null, quote.IsPhysical ? quote.PackagingAmountInNoor : null,
                quote.EstimatedCarrierCostIrr, setting?.PackagingMode == ShippingPackagingMode.Postex,
                lines.Select(x => new LineFacts(CheckoutBatch.ItemTypeKey(x.Type), x.ExternalItemId,
                    x.UnitSupplyCostAmount, x.UnitSupplyCostCurrency, x.Parcel)).ToArray(),
                snapshot));
            LogFallback(batch.Id, quote);
        }

        var address = raw.AddressSnapshot;
        return new(raw.ReservationSetId, raw.BuyerExternalUserId, raw.State, raw.QuoteVersion, raw.ExpiresAtUtc,
            MakeQuote(raw.CouponCode, raw.AddressVersion, groups),
            new(address.Province, address.City, address.PostalCode, address.FullAddress, address.RecipientName,
                address.RecipientPhone, address.CityDocumentId!, address.Version), details.ToArray());
    }

    private async Task<(ShippingOrigin?, ShippingOriginSetting?, ShippingRegion?)> ReadOriginAsync(
        string? slug,
        bool includeRegion,
        CancellationToken ct)
    {
        if (slug is null)
        {
            return (null, null, null);
        }

        var origin = await origins.GetOriginBySlugForSellerAsync(slug, FinancialScope.TarheElahi, ct);
        if (origin is null)
        {
            return (null, null, null);
        }

        var setting = await origins.GetOriginSettingAsync(origin.Id, ct);
        var region = includeRegion && origin.RegionId is { } regionId
            ? await origins.GetRegionByIdAsync(regionId, FinancialScope.TarheElahi, ct)
            : null;
        return (origin, setting, region);
    }

    private static Result<CartQuote>? ValidateRegion(ShippingOrigin origin, ShippingRegion? region)
    {
        if (ShippingOrigin.RequiresRegion(origin.SellerId) && region is not { IsActive: true })
        {
            return Result<CartQuote>.Conflict(
                ApplicationErrors.ShippingQuote_InvalidConfiguration,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        if (region is not null && !string.Equals(region.SellerId, origin.SellerId, StringComparison.Ordinal))
        {
            return Result<CartQuote>.Conflict(
                ApplicationErrors.ShippingQuote_InvalidConfiguration,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        return null;
    }

    private static Result<CartShippingSnapshot> BuildSnapshot(
        string? destinationCityCode,
        ShippingOrigin origin,
        ShippingRegion? region,
        ShippingOriginSetting setting,
        ShippingGroupQuote quote)
    {
        if (ValidateRegion(origin, region) is { } regionError)
        {
            return CartFailureCopy.Copy<CartShippingSnapshot>(regionError);
        }

        if (!int.TryParse(destinationCityCode, NumberStyles.None, CultureInfo.InvariantCulture, out var destination)
            || destination <= 0)
        {
            return Result<CartShippingSnapshot>.Failure(
                ApplicationErrors.ShippingQuote_InvalidParcelOrDestination,
                PostexQuoteErrorCodes.InvalidInput);
        }

        var sender = origin.SenderProfile;
        if (sender is null || sender.IsSample())
        {
            return Result<CartShippingSnapshot>.Conflict(
                ApplicationErrors.ShippingQuote_InvalidConfiguration,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        var appliedCostMode = quote.AppliedCostMode ?? setting.CostMode;
        var appliedPackagingMode = quote.AppliedPackagingMode ?? setting.PackagingMode;
        var snapshot = CartShippingSnapshot.Create(
            region,
            destination,
            sender,
            setting,
            appliedCostMode,
            appliedPackagingMode,
            quote.IsFreeShipping,
            quote.BaseShippingAmountInNoor,
            quote.UsedFallback,
            quote.FallbackReason);
        return Result<CartShippingSnapshot>.Success(snapshot);
    }

    private async Task<decimal?> ReadRateAsync(IReadOnlyList<CartFactsLine> items, CancellationToken ct) =>
        items.Any(x => x.Type == ProductItemType.Product)
            ? await PurchaseReferenceRateReader.ReadAsync(settings, ct)
            : 1m;

    private static CartQuoteItem[]? MapItems(IReadOnlyList<CartFactsLine> items, decimal rate)
    {
        var result = new List<CartQuoteItem>(items.Count);
        long declaredValue = 0;
        foreach (var item in items)
        {
            ParcelFacts? parcel = null;
            if (item.Parcel is { } raw)
            {
                if (item.NetAmountInNoor > decimal.Floor((long.MaxValue - declaredValue) / rate))
                {
                    return null;
                }

                parcel = new(raw.WeightGrams, raw.LengthCm, raw.WidthCm, raw.HeightCm,
                    (long)(item.NetAmountInNoor * rate), raw.IsFragile, raw.BoxTypeId);
                declaredValue += parcel.DeclaredValueIrr;
            }

            result.Add(new(item.ExternalId, item.Title, item.BasePriceInNoor, item.ItemDiscountInNoor,
                item.CouponDiscountInNoor, item.NetAmountInNoor, item.Type, item.ParentExternalId, item.Quantity,
                parcel, item.UnitSupplyCostAmount, item.UnitSupplyCostCurrency));
        }

        return result.ToArray();
    }

    private static BatchGroup MapGroup(CartFactsGroup group, ShippingGroupQuote quote, ShippingOrigin? origin) =>
        new(group.GroupKey, group.ShippingOriginId, origin?.DisplayName, quote.IsPhysical ? quote.RuleLabel : null,
            group.Items.Select(x => new BatchLine(CheckoutBatch.ItemTypeKey(x.Type), x.ExternalId, x.ParentExternalId,
                x.Quantity, x.Title, x.BasePriceInNoor, x.ItemDiscountInNoor, x.CouponDiscountInNoor, x.NetAmountInNoor)).ToArray(),
            new(group.Totals.OriginalTotalInNoor, group.Totals.ItemDiscountInNoor, group.Totals.CouponDiscountInNoor,
                quote.ShippingAmountInNoor, quote.PayableTotalInNoor));

    private static BatchQuote MakeQuote(string? coupon, string? version, List<BatchGroup> groups) =>
        new(coupon, version, groups.ToArray(), new(groups.Sum(x => x.Totals.OriginalTotalInNoor),
            groups.Sum(x => x.Totals.ItemDiscountInNoor), groups.Sum(x => x.Totals.CouponDiscountInNoor),
            groups.Sum(x => x.Totals.ShippingAmountInNoor), groups.Sum(x => x.Totals.PriceInNoor)));

    private static T Require<T>(Result<T> result, Guid id)
    {
        if (result.IsSuccess)
        {
            return result.Value;
        }

        if (result.ErrorCode is CartErrorCodes.BatchUnavailable or CartErrorCodes.Unavailable)
        {
            throw new InvalidOperationException(CartErrorCodes.BatchUnavailable);
        }

        var httpStatus = result.Status == ResultStatus.Failure ? 400 : 409;
        throw new ReservationException((result as ICartFactsBatchFailure)?.Error ??
            new(result.ErrorCode ?? CartErrorCodes.BatchConflict, result.ErrorMessage ?? CartErrors.Conflict, id, []),
            httpStatus);
    }

    private static ReservationException Invalid(Guid id) =>
        new(new(CartErrorCodes.BatchConflict, CartErrors.Invalid, id, []));

    private void LogFallback(Guid id, ShippingGroupQuote quote)
    {
        if (quote.UsedFallback)
        {
            logger.LogWarning("[SHIPPING_FALLBACK] ReservationId={ReservationId} OriginId={OriginId} Reason={Reason} Amount={Amount}",
                id, quote.ShippingOriginId, quote.FallbackReason, quote.ShippingAmountInNoor);
        }
    }
}
