using System.Globalization;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Services;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

/// <summary>
/// استعلام گروه مستقل با تنظیمات خوانده‌شده از همان مبدأ؛ فراخوانی فقط بیرون تراکنش و قفل رزرو مجاز است.
/// اتصال به گردش خرید در مرحلهٔ C انجام می‌شود.
/// </summary>
public sealed class ShippingQuoteService(IPostexQuoteClient postex, ISystemSettingRepository settings)
{
    // سقف ارزش اعلامی شرکت ملی پست در مسیر موجود cartShipping.js.
    private const long IranPostMaxDeclaredValueIrr = 5_000_000_000L;

    public Task<Result<ShippingGroupQuote>> QuoteGroupAsync(
        CartFactsGroup group, ShippingOrigin? origin, ShippingOriginSetting? setting,
        string? destinationCityCode, CancellationToken ct, decimal? referenceRate = null) =>
        QuoteAsync(group.Items, group.ShippingOriginId, origin, setting, destinationCityCode,
            (price, rate, fallbackReason) => ShippingQuoteCalculator.CalculateGroup(group, setting, price, rate, fallbackReason), ct, referenceRate);

    public Task<Result<ShippingGroupQuote>> QuoteSinglePrepareAsync(
        CartFactsPrepareResponse response, ShippingOrigin? origin, ShippingOriginSetting? setting,
        CancellationToken ct, decimal? referenceRate = null) =>
        QuoteAsync(response.Items, response.ShippingOriginId, origin, setting, response.DestinationCityCode,
            (price, rate, fallbackReason) => ShippingQuoteCalculator.CalculateSinglePrepare(response, setting, price, rate, fallbackReason), ct, referenceRate);

    private async Task<Result<ShippingGroupQuote>> QuoteAsync(
        IReadOnlyList<CartFactsLine> lines, string? originId, ShippingOrigin? origin,
        ShippingOriginSetting? setting, string? destinationCityCode,
        Func<PostexQuotePrice?, decimal, string?, Result<ShippingGroupQuote>> calculate, CancellationToken ct, decimal? referenceRate)
    {
        var initial = calculate(null, 0m, null);
        var requiresOnline = initial.ErrorCode is ShippingQuoteErrorCodes.PostexQuoteRequired
            or ShippingQuoteErrorCodes.PostexPackagingQuoteRequired;
        if (!initial.IsSuccess && !requiresOnline)
        {
            return initial;
        }

        if (initial.IsSuccess && !initial.Value.IsPhysical)
        {
            return initial;
        }

        var sender = origin?.SenderProfile;
        if (origin is null || !origin.IsActive || sender is null || sender.IsSample()
            || sender.CityId <= 0 || setting is null || setting.Id != origin.Id
            || !string.Equals(origin.OriginId, originId, StringComparison.Ordinal)
            || (setting.CollectionType == ShippingCollectionType.PickUp && !sender.HasPickupCoordinates))
        {
            return Result<ShippingGroupQuote>.Conflict(ApplicationErrors.ShippingQuote_InvalidConfiguration,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        if (!requiresOnline)
        {
            return initial;
        }

        if (!int.TryParse(destinationCityCode, NumberStyles.None, CultureInfo.InvariantCulture, out var destination)
            || destination <= 0)
        {
            return Result<ShippingGroupQuote>.Failure(
                ApplicationErrors.ShippingQuote_DestinationRequired,
                ShippingQuoteErrorCodes.DestinationRequired);
        }

        var rate = referenceRate ?? await PurchaseReferenceRateReader.ReadAsync(settings, ct);
        if (rate is null)
        {
            return Result<ShippingGroupQuote>.Failure(ApplicationErrors.ShippingQuote_InvalidRate,
                ShippingQuoteErrorCodes.InvalidOriginSetting);
        }

        var parcel = BuildParcel(lines, rate.Value);
        if (parcel is null || (setting.CourierCode == "IR_POST" && parcel.DeclaredValueIrr > IranPostMaxDeclaredValueIrr))
        {
            return InvalidInput();
        }

        var request = new PostexQuoteRequest(sender.CityId, destination, setting.CollectionType,
            setting.CourierCode, setting.ServiceType, parcel, setting.PackagingMode == ShippingPackagingMode.Postex);
        var response = await postex.QuoteAsync(request, ct);
        if (!response.IsSuccess)
        {
            if (ShippingQuoteCalculator.IsFallbackEligibleError(response.ErrorCode))
            {
                return calculate(null, rate.Value, response.ErrorCode);
            }

            return response.Status == ResultStatus.Failure
                ? Result<ShippingGroupQuote>.Failure(response.ErrorMessage!, response.ErrorCode)
                : Result<ShippingGroupQuote>.Conflict(response.ErrorMessage!, response.ErrorCode);
        }

        return calculate(response.Value, rate.Value, null);
    }

    private static ParcelFacts? BuildParcel(IReadOnlyList<CartFactsLine> lines, decimal rate)
    {
        long weight = 0;
        long quantity = 0;
        var boxId = 0;
        var fragile = false;
        long value = 0;
        foreach (var line in lines.Where(x => x.Type == ProductItemType.Product))
        {
            var parcel = line.Parcel;
            if (parcel is null || parcel.WeightGrams <= 0
                || !PostexStandardBoxes.TryGet(parcel.BoxTypeId, out var size)
                || size != new PostexStandardBoxes.Size(parcel.LengthCm, parcel.WidthCm, parcel.HeightCm))
            {
                return null;
            }

            // پیش از ضرب و جمع، ظرفیت قرارداد ریالی کنترل شود.
            if (line.NetAmountInNoor < 0m || line.NetAmountInNoor > decimal.Floor((long.MaxValue - value) / rate))
            {
                return null;
            }

            value += (long)(line.NetAmountInNoor * rate);
            weight += parcel.WeightGrams;
            quantity += line.Quantity;
            boxId = Math.Max(boxId, parcel.BoxTypeId);
            fragile |= parcel.IsFragile;
        }

        if (weight is <= 0 or > int.MaxValue || quantity <= 0)
        {
            return null;
        }

        var finalBox = PostexStandardBoxes.ShipmentBoxTypeId(boxId, quantity > 1 ? 2 : 1, null);
        if (!PostexStandardBoxes.TryGet(finalBox, out var dimensions))
        {
            return null;
        }

        // تصمیم مالک: فقط برای مجموع خالص صفر، ارزش اعلامی ده هزار تومان است.
        if (value == 0)
        {
            value = ParcelFacts.MinimumZeroDeclaredValueIrr;
        }

        return new ParcelFacts((int)weight, dimensions.LengthCm, dimensions.WidthCm,
            dimensions.HeightCm, value, fragile, finalBox);
    }

    private static Result<ShippingGroupQuote> InvalidInput() =>
        Result<ShippingGroupQuote>.Failure(ApplicationErrors.ShippingQuote_InvalidParcelOrDestination,
            PostexQuoteErrorCodes.InvalidInput);
}
