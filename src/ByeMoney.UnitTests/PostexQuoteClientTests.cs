using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.PostexIntegration;
using ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

namespace ByeMoney.UnitTests;

public sealed class PostexQuoteClientTests
{
    private static readonly PostexQuoteRequest Request = new(573, 259, ShippingCollectionType.PickUp,
        "IR_POST", "EXPRESS", new ParcelFacts(500, 15, 10, 20, 10000, true, 5), true);

    [Fact]
    public async Task SendsOriginSpecificContractAndParsesTotalAndPackaging()
    {
        var handler = new Handler(HttpStatusCode.OK, """{"total_cost":1234,"value_added_service_price":234,"excluded_services":{}}""");
        var result = await Client(handler).QuoteAsync(Request, default);

        Assert.True(result.IsSuccess);
        Assert.Equal(new PostexQuotePrice(1234, 234), result.Value);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("/api/v1/shipping/quotes", handler.Path);
        using var body = JsonDocument.Parse(handler.Body!);
        var root = body.RootElement;
        Assert.Equal(573, root.GetProperty("from_city_code").GetInt32());
        Assert.Equal("pick_up", root.GetProperty("collection_type").GetString());
        Assert.Equal("IR_POST", root.GetProperty("courier").GetProperty("courier_code").GetString());
        Assert.Equal("EXPRESS", root.GetProperty("courier").GetProperty("service_type").GetString());
        var parcel = root.GetProperty("parcels")[0];
        Assert.Equal(259, parcel.GetProperty("to_city_code").GetInt32());
        Assert.Equal("SENDER", parcel.GetProperty("payment_type").GetString());
        var properties = parcel.GetProperty("parcel_properties");
        Assert.Equal(5, properties.GetProperty("box_type_id").GetInt32());
        Assert.Equal(500, properties.GetProperty("total_weight").GetInt32());
        Assert.Equal(10000, properties.GetProperty("total_value").GetInt64());
        Assert.True(properties.GetProperty("is_fragile").GetBoolean());
        Assert.True(root.GetProperty("value_added_service").GetProperty("request_packaging").GetBoolean());
    }

    [Theory]
    [InlineData(401, "", PostexQuoteErrorCodes.Authentication)]
    [InlineData(403, "", PostexQuoteErrorCodes.Authentication)]
    [InlineData(429, "", PostexQuoteErrorCodes.RateLimited)]
    [InlineData(503, "", PostexQuoteErrorCodes.ServiceUnavailable)]
    [InlineData(408, "", PostexQuoteErrorCodes.Timeout)]
    [InlineData(400, "not json", PostexQuoteErrorCodes.BusinessRejected)]
    [InlineData(400, "{\"invalid_fields\":{\"courier\":[\"invalid\"]}}", PostexQuoteErrorCodes.InvalidInput)]
    [InlineData(200, "{\"isSuccess\":false,\"total_cost\":100}", PostexQuoteErrorCodes.BusinessRejected)]
    [InlineData(200, "{\"total_cost\":100,\"excluded_services\":{\"packaging\":\"unavailable\"}}", PostexQuoteErrorCodes.BusinessRejected)]
    [InlineData(200, "{}", PostexQuoteErrorCodes.InvalidResponse)]
    [InlineData(200, "{\"total_cost\":null}", PostexQuoteErrorCodes.InvalidResponse)]
    [InlineData(200, "{\"total_cost\":10.5}", PostexQuoteErrorCodes.InvalidResponse)]
    [InlineData(200, "{\"total_cost\":-10}", PostexQuoteErrorCodes.InvalidResponse)]
    [InlineData(200, "{\"total_cost\":10}", PostexQuoteErrorCodes.InvalidResponse)]
    [InlineData(200, "{\"total_cost\":10,\"value_added_service_price\":11}", PostexQuoteErrorCodes.InvalidResponse)]
    [InlineData(206, "{\"total_cost\":10}", PostexQuoteErrorCodes.InvalidResponse)]
    public async Task DistinguishesFailuresWithoutRetry(int status, string body, string code)
    {
        var handler = new Handler((HttpStatusCode)status, body);
        var result = await Client(handler).QuoteAsync(Request, default);
        Assert.False(result.IsSuccess);
        Assert.Equal(code, result.ErrorCode);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task ManualPackagingNeedsOnlyTotal()
    {
        var result = await Client(new Handler(HttpStatusCode.OK, "{\"total_cost\":1234}"))
            .QuoteAsync(Request with { RequestPackaging = false }, default);
        Assert.Equal(new PostexQuotePrice(1234, 0), result.Value);
    }

    [Fact]
    public async Task NullExcludedServicesIsAcceptedWhenPackagingRequested()
    {
        var result = await Client(new Handler(HttpStatusCode.OK, "{\"total_cost\":1234,\"value_added_service_price\":234,\"excluded_services\":null}"))
            .QuoteAsync(Request, default);
        Assert.True(result.IsSuccess);
        Assert.Equal(new PostexQuotePrice(1234, 234), result.Value);
    }

    [Theory]
    [InlineData(false, PostexQuoteErrorCodes.NotConfigured)]
    [InlineData(true, PostexQuoteErrorCodes.InvalidInput)]
    public async Task RejectsLocalConfigurationOrInputWithoutHttp(bool enabled, string code)
    {
        var handler = new Handler(HttpStatusCode.OK, "{}");
        var result = await Client(handler, enabled).QuoteAsync(Request with { DestinationCityCode = 0 }, default);
        Assert.Equal(code, result.ErrorCode);
        if (code == PostexQuoteErrorCodes.InvalidInput)
        {
            Assert.Equal(ByeMoney.Domain.Common.ResultStatus.Failure, result.Status);
        }
        Assert.Equal(0, handler.Calls);
    }

    [Theory]
    [InlineData(false, PostexQuoteErrorCodes.Network)]
    [InlineData(true, PostexQuoteErrorCodes.Timeout)]
    public async Task DistinguishesTransportFailure(bool timeout, string code)
    {
        var handler = new Handler(HttpStatusCode.OK, "{}");
        handler.Exception = timeout ? new TaskCanceledException() : new HttpRequestException();
        var result = await Client(handler).QuoteAsync(Request, default);
        Assert.Equal(code, result.ErrorCode);
    }

    [Fact]
    public async Task DoesNotClassifyCallerCancellationAsServiceTimeout()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var handler = new Handler(HttpStatusCode.OK, "{}") { Exception = new TaskCanceledException() };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Client(handler).QuoteAsync(Request, cts.Token));
    }

    [Fact]
    public async Task TimeoutWhileReadingBadRequestBodyRemainsBusinessRejected()
    {
        var handler = new ThrowingContentHandler(HttpStatusCode.BadRequest, new TaskCanceledException());
        var client = new PostexQuoteClient(
            new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") },
            new PostexOptions { Enabled = true, ApiKey = "test" });
        var result = await client.QuoteAsync(Request, default);
        Assert.False(result.IsSuccess);
        Assert.Equal(PostexQuoteErrorCodes.BusinessRejected, result.ErrorCode);
    }

    private sealed class ThrowingContentHandler(HttpStatusCode status, Exception readException) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new ThrowingContent(readException) });
    }

    private sealed class ThrowingContent(Exception readException) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            Task.FromException(readException);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static PostexQuoteClient Client(Handler handler, bool enabled = true) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") },
            new PostexOptions { Enabled = enabled, ApiKey = "test" });

    private sealed class Handler(HttpStatusCode status, string responseBody) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string? Path { get; private set; }
        public string? Body { get; private set; }
        public Exception? Exception { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            if (Exception is not null)
            {
                throw Exception;
            }

            Path = request.RequestUri!.AbsolutePath;
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status) { Content = new StringContent(responseBody, Encoding.UTF8, "application/json") };
        }
    }
}
