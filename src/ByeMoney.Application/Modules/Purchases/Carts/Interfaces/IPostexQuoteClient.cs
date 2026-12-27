using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.Carts.Interfaces;

public sealed record PostexQuoteRequest(
    int FromCityCode,
    int DestinationCityCode,
    ShippingCollectionType CollectionType,
    string CourierCode,
    string ServiceType,
    ParcelFacts Parcel,
    bool RequestPackaging);

public sealed record PostexQuotePrice(long TotalCostIrr, long PackagingCostIrr);

public static class PostexQuoteErrorCodes
{
    public const string NotConfigured = "POSTEX_QUOTE_NOT_CONFIGURED";
    public const string InvalidInput = "POSTEX_QUOTE_INVALID_INPUT";
    public const string BusinessRejected = "POSTEX_QUOTE_BUSINESS_REJECTED";
    public const string Authentication = "POSTEX_QUOTE_AUTHENTICATION";
    public const string RateLimited = "POSTEX_QUOTE_RATE_LIMITED";
    public const string ServiceUnavailable = "POSTEX_QUOTE_SERVICE_UNAVAILABLE";
    public const string Timeout = "POSTEX_QUOTE_TIMEOUT";
    public const string Network = "POSTEX_QUOTE_NETWORK";
    public const string InvalidResponse = "POSTEX_QUOTE_INVALID_RESPONSE";
}

public interface IPostexQuoteClient
{
    Task<Result<PostexQuotePrice>> QuoteAsync(PostexQuoteRequest request, CancellationToken ct);
}
