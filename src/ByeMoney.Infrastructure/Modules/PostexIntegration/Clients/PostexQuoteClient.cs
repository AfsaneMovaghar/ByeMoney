using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

public sealed class PostexQuoteClient(
    HttpClient http,
    PostexOptions options,
    PostexQuoteCircuitBreaker? circuitBreaker = null) : IPostexQuoteClient
{
    public const string Endpoint = "api/v1/shipping/quotes";

    public async Task<Result<PostexQuotePrice>> QuoteAsync(PostexQuoteRequest request, CancellationToken ct)
    {
        if (!options.Enabled || string.IsNullOrWhiteSpace(options.ApiKey) || http.BaseAddress is null)
        {
            return Failed(PostexQuoteErrorCodes.NotConfigured, ApplicationErrors.ShippingQuote_InvalidConfiguration);
        }

        var parcel = request.Parcel;
        if (request.FromCityCode <= 0 || request.DestinationCityCode <= 0 || !parcel.IsComplete
            || !Enum.IsDefined(request.CollectionType)
            || !ShippingDispatchCodeRule.TryNormalize(request.CourierCode, out var courier)
            || !ShippingDispatchCodeRule.TryNormalize(request.ServiceType, out var service)
            || !ShippingDispatchCodeRule.IsCourierServiceCompatible(courier, service))
        {
            return Failed(PostexQuoteErrorCodes.InvalidInput, ApplicationErrors.ShippingQuote_InvalidParcelOrDestination);
        }

        var isProbe = false;
        if (circuitBreaker is not null && !circuitBreaker.TryAcquire(out isProbe))
        {
            return ServiceFailure(PostexQuoteErrorCodes.ServiceUnavailable);
        }

        var body = new
        {
            collection_type = ShippingCollectionTypeCodes.ToCode(request.CollectionType),
            from_city_code = request.FromCityCode,
            courier = new { courier_code = courier, service_type = service },
            parcels = new[]
            {
                new
                {
                    custom_parcel_id = "cart-shipping",
                    to_city_code = request.DestinationCityCode,
                    payment_type = PostexShipmentContract.FreightPayer,
                    parcel_properties = new
                    {
                        box_type_id = parcel.BoxTypeId,
                        length = parcel.LengthCm,
                        width = parcel.WidthCm,
                        height = parcel.HeightCm,
                        total_weight = parcel.WeightGrams,
                        is_fragile = parcel.IsFragile,
                        is_liquid = PostexShipmentContract.ShipsLiquid,
                        total_value = parcel.DeclaredValueIrr,
                        pre_paid_amount = PostexShipmentContract.PrepaidAmount,
                        total_value_currency = PostexShipmentContract.ValueCurrency
                    }
                }
            },
            value_added_service = new
            {
                request_label = PostexShipmentContract.RequestLabel,
                request_packaging = request.RequestPackaging,
                request_sms_notification = PostexShipmentContract.RequestSmsNotification
            }
        };

        var quoteTimeoutSeconds = options.QuoteTimeoutSeconds > 0 ? options.QuoteTimeoutSeconds : 3;
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(quoteTimeoutSeconds));
        var requestCt = timeoutCts.Token;
        var probeSettled = false;

        try
        {
            using var httpRequest = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = JsonContent.Create(body)
            };
            using var response = await http.SendAsync(httpRequest, HttpCompletionOption.ResponseHeadersRead, requestCt);
            var status = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                probeSettled = true;
                return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.Authentication), isProbe);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                probeSettled = true;
                return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.RateLimited), isProbe);
            }

            if (response.StatusCode == HttpStatusCode.RequestTimeout)
            {
                probeSettled = true;
                return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.Timeout), isProbe);
            }

            if (status >= 500)
            {
                probeSettled = true;
                return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.ServiceUnavailable), isProbe);
            }

            if (status is >= 400 and < 500)
            {
                // رد 4xx حتی با بدنهٔ خراب نباید به اختلال قابل fallback تبدیل شود.
                if (status is 400 or 422 && await HasInvalidFieldsAsync(response, requestCt, ct))
                {
                    probeSettled = true;
                    return CompleteFailure(
                        Failed(PostexQuoteErrorCodes.InvalidInput, ApplicationErrors.ShippingQuote_InvalidParcelOrDestination),
                        isProbe);
                }

                probeSettled = true;
                return CompleteFailure(
                    Failed(PostexQuoteErrorCodes.BusinessRejected, ApplicationErrors.ShippingQuote_BusinessRejected),
                    isProbe);
            }

            if (response.StatusCode != HttpStatusCode.OK)
            {
                probeSettled = true;
                return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.InvalidResponse), isProbe);
            }

            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(requestCt));
            var parsed = ParsePrice(json.RootElement, request.RequestPackaging);
            probeSettled = true;
            if (parsed.IsSuccess)
            {
                circuitBreaker?.RecordSuccess(isProbe);
                return parsed;
            }

            return CompleteFailure(parsed, isProbe);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            probeSettled = true;
            return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.Timeout), isProbe);
        }
        catch (HttpRequestException)
        {
            probeSettled = true;
            return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.Network), isProbe);
        }
        catch (IOException)
        {
            probeSettled = true;
            return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.Network), isProbe);
        }
        catch (JsonException)
        {
            probeSettled = true;
            return CompleteFailure(ServiceFailure(PostexQuoteErrorCodes.InvalidResponse), isProbe);
        }
        finally
        {
            if (isProbe && !probeSettled)
            {
                circuitBreaker?.ReleaseProbeOnCallerCancel(isProbe);
            }
        }
    }

    private Result<PostexQuotePrice> CompleteFailure(Result<PostexQuotePrice> result, bool isProbe)
    {
        circuitBreaker?.RecordFailure(result.ErrorCode, isProbe);
        return result;
    }

    private static Result<PostexQuotePrice> ParsePrice(JsonElement root, bool requestPackaging)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return ServiceFailure(PostexQuoteErrorCodes.InvalidResponse);
        }

        if (HasInvalidFields(root))
        {
            return Failed(PostexQuoteErrorCodes.InvalidInput, ApplicationErrors.ShippingQuote_InvalidParcelOrDestination);
        }

        if (root.TryGetProperty("isSuccess", out var success) && success.ValueKind == JsonValueKind.False)
        {
            return Failed(PostexQuoteErrorCodes.BusinessRejected, ApplicationErrors.ShippingQuote_BusinessRejected);
        }

        if (root.TryGetProperty("isSuccess", out success) && success.ValueKind != JsonValueKind.True)
        {
            return ServiceFailure(PostexQuoteErrorCodes.InvalidResponse);
        }

        if (requestPackaging && root.TryGetProperty("excluded_services", out var excluded)
            && excluded.ValueKind != JsonValueKind.Null)
        {
            if (excluded.ValueKind != JsonValueKind.Object)
            {
                return ServiceFailure(PostexQuoteErrorCodes.InvalidResponse);
            }

            if (excluded.EnumerateObject().Any())
            {
                return Failed(PostexQuoteErrorCodes.BusinessRejected, ApplicationErrors.ShippingQuote_BusinessRejected);
            }
        }

        if (!TryReadAmount(root, "total_cost", out var total))
        {
            return ServiceFailure(PostexQuoteErrorCodes.InvalidResponse);
        }

        long packaging = 0;
        // تنها خدمت ارزش‌افزودهٔ فعال بسته‌بندی است؛ قیمت تجمیعی آن در قرارداد پستکس آمده است.
        if (requestPackaging && (!TryReadAmount(root, "value_added_service_price", out packaging) || packaging > total))
        {
            return ServiceFailure(PostexQuoteErrorCodes.InvalidResponse);
        }

        return Result<PostexQuotePrice>.Success(new PostexQuotePrice(total, packaging));
    }

    private static bool TryReadAmount(JsonElement root, string property, out long amount)
    {
        amount = 0;
        return root.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt64(out amount) && amount >= 0;
    }

    private static async Task<bool> HasInvalidFieldsAsync(HttpResponseMessage response, CancellationToken ct, CancellationToken callerCt)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return HasInvalidFields(json.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
        catch (OperationCanceledException) when (!callerCt.IsCancellationRequested)
        {
            return false;
        }
    }

    private static bool HasInvalidFields(JsonElement root) =>
        root.ValueKind == JsonValueKind.Object && root.TryGetProperty("invalid_fields", out var fields)
        && fields.ValueKind == JsonValueKind.Object && fields.EnumerateObject().Any();

    private static Result<PostexQuotePrice> ServiceFailure(string code) =>
        Failed(code, ApplicationErrors.ShippingQuote_ServiceUnavailable);

    private static Result<PostexQuotePrice> Failed(string code, string message) =>
        code == PostexQuoteErrorCodes.InvalidInput
            ? Result<PostexQuotePrice>.Failure(message, code)
            : Result<PostexQuotePrice>.Conflict(message, code);
}
