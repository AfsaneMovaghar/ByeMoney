using System.Text.Json.Serialization;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Contracts;

internal sealed record TarhElahiCartFactsItemRequest(
    string Type,
    string ExternalId,
    int Quantity);

internal sealed record TarhElahiCartFactsPreviewRequest(
    string BuyerExternalUserId,
    IReadOnlyList<TarhElahiCartFactsItemRequest> Items,
    string? CouponCode);

internal sealed record TarhElahiCartFactsPrepareRequest(
    Guid CartId,
    string BuyerExternalUserId,
    IReadOnlyList<TarhElahiCartFactsItemRequest> Items,
    string? CouponCode,
    DateTime? ExpiresAtUtc);

internal sealed record TarhElahiBatchCartFactsPrepareRequest(
    Guid ReservationSetId,
    string BuyerExternalUserId,
    IReadOnlyList<TarhElahiCartFactsItemRequest> Items,
    string? CouponCode,
    DateTime ExpiresAtUtc);

internal sealed record TarhElahiCartFactsParcel(
    int? WeightGrams,
    int? LengthCm,
    int? WidthCm,
    int? HeightCm,
    bool? IsFragile,
    int? BoxTypeId);

internal sealed record TarhElahiCartFactsLine(
    ProductItemType Type,
    string? ExternalId,
    string? ParentExternalId,
    string? Title,
    int Quantity,
    decimal BasePriceInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal NetAmountInNoor,
    decimal? UnitSupplyCostAmount,
    string? UnitSupplyCostCurrency,
    TarhElahiCartFactsParcel? Parcel);

internal sealed record TarhElahiCartFactsGoodsTotals(
    decimal OriginalTotalInNoor,
    decimal ItemDiscountInNoor,
    decimal CouponDiscountInNoor,
    decimal GoodsSubtotalAfterItemDiscountInNoor,
    decimal NetTotalInNoor);

internal sealed record TarhElahiCartFactsGroup(
    string? GroupKey,
    Guid? ReservationId,
    string? ShippingOriginId,
    string? ShippingOriginLabel,
    IReadOnlyList<TarhElahiCartFactsLine>? Items,
    TarhElahiCartFactsGoodsTotals? Totals);

internal sealed record TarhElahiCartFactsPreviewResponse(
    string? ContractVersion,
    string? Route,
    string? CouponCode,
    string? AddressVersion,
    TarhElahiCartAddressSnapshot? AddressSnapshot,
    string? DestinationCityCode,
    IReadOnlyList<TarhElahiCartFactsGroup>? Groups,
    TarhElahiCartFactsGoodsTotals? Totals);

internal sealed record TarhElahiCartFactsPrepareResponse(
    string? ContractVersion,
    Guid CartId,
    Guid ReservationId,
    string? BuyerExternalUserId,
    string? State,
    [property: JsonPropertyName("expiresAtUtc")]
    DateTimeOffset? ExpiresAtUtc,
    string? CouponCode,
    string? AddressVersion,
    TarhElahiCartAddressSnapshot? AddressSnapshot,
    string? DestinationCityCode,
    string? ShippingOriginId,
    string? ShippingOriginLabel,
    IReadOnlyList<TarhElahiCartFactsLine>? Items,
    TarhElahiCartFactsGoodsTotals? Totals);

internal sealed record TarhElahiBatchCartFactsPrepareResponse(
    string? ContractVersion,
    Guid ReservationSetId,
    string? BuyerExternalUserId,
    string? State,
    Guid QuoteVersion,
    [property: JsonPropertyName("expiresAtUtc")]
    DateTimeOffset? ExpiresAtUtc,
    string? CouponCode,
    string? AddressVersion,
    TarhElahiCartAddressSnapshot? AddressSnapshot,
    string? DestinationCityCode,
    IReadOnlyList<TarhElahiCartFactsGroup>? Groups,
    TarhElahiCartFactsGoodsTotals? Totals);
