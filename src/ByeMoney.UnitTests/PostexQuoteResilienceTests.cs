using System.Net;
using System.Text;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.PostexIntegration;
using ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;
using Microsoft.Extensions.Logging;

namespace ByeMoney.UnitTests;

public sealed class PostexQuoteResilienceTests
{
    private const string SecretApiKey = "super-secret-postex-key-12345";

    private static readonly PostexQuoteRequest Request = new(
        573,
        259,
        ShippingCollectionType.PickUp,
        "IR_POST",
        "EXPRESS",
        new ParcelFacts(500, 15, 10, 20, 10000, true, 5),
        true);

    [Fact]
    public async Task EnforcesIndependentQuoteTimeoutWithoutChangingHttpClientTimeout()
    {
        var handler = new ScriptedHandler(async (_, ct) =>
        {
            await Task.Delay(TimeSpan.FromSeconds(10), ct);
            return JsonResponse(HttpStatusCode.OK, """{"total_cost":1000,"value_added_service_price":200}""");
        });

        var options = new PostexOptions
        {
            Enabled = true,
            ApiKey = SecretApiKey,
            TimeoutSeconds = 20,
            QuoteTimeoutSeconds = 1
        };

        using var http = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://example.test/"),
            Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds)
        };

        var client = new PostexQuoteClient(http, options);
        var result = await client.QuoteAsync(Request, default);

        Assert.False(result.IsSuccess);
        Assert.Equal(PostexQuoteErrorCodes.Timeout, result.ErrorCode);
        Assert.Equal(TimeSpan.FromSeconds(20), http.Timeout);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task OpensCircuitAfterConsecutiveServiceFailuresThenFastFailsAndRecoversWithSingleAlerts()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var logger = new RecordingLogger<PostexQuoteCircuitBreaker>();
        var options = CreateOptions(failureThreshold: 3, breakSeconds: 30);
        var breaker = new PostexQuoteCircuitBreaker(options, time, logger);

        var statusToReturn = HttpStatusCode.ServiceUnavailable;
        var bodyToReturn = "{}";
        var handler = new ScriptedHandler((_, _) =>
            Task.FromResult(JsonResponse(statusToReturn, bodyToReturn)));
        var client = CreateClient(handler, options, breaker);

        for (var i = 0; i < 3; i++)
        {
            var r = await client.QuoteAsync(Request, default);
            Assert.Equal(PostexQuoteErrorCodes.ServiceUnavailable, r.ErrorCode);
        }

        Assert.Equal(3, handler.Calls);
        Assert.Single(logger.Entries, e => e.EventId.Id == PostexQuoteCircuitBreaker.OutageStartedEventId);

        // During break period, requests fast-fail without calling HTTP.
        var fastFail = await client.QuoteAsync(Request, default);
        Assert.Equal(PostexQuoteErrorCodes.ServiceUnavailable, fastFail.ErrorCode);
        Assert.Equal(3, handler.Calls);

        // After break expires, failed probe re-opens circuit WITHOUT duplicate outage alert.
        time.Advance(TimeSpan.FromSeconds(30));
        var failedProbe = await client.QuoteAsync(Request, default);
        Assert.Equal(PostexQuoteErrorCodes.ServiceUnavailable, failedProbe.ErrorCode);
        Assert.Equal(4, handler.Calls);
        Assert.Single(logger.Entries, e => e.EventId.Id == PostexQuoteCircuitBreaker.OutageStartedEventId);

        // Another break window passes; now Postex recovers.
        time.Advance(TimeSpan.FromSeconds(30));
        statusToReturn = HttpStatusCode.OK;
        bodyToReturn = """{"total_cost":1500,"value_added_service_price":300,"excluded_services":{}}""";

        var recovered = await client.QuoteAsync(Request, default);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(5, handler.Calls);
        Assert.Single(logger.Entries, e => e.EventId.Id == PostexQuoteCircuitBreaker.OutageRecoveredEventId);

        // No sensitive data or API key in any log entry.
        Assert.All(logger.Entries, entry => Assert.DoesNotContain(SecretApiKey, entry.Message, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LocalAndBusinessErrorsDoNotOpenCircuitOrBlockHealthyOrigins()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var logger = new RecordingLogger<PostexQuoteCircuitBreaker>();
        var options = CreateOptions(failureThreshold: 2, breakSeconds: 30);
        var breaker = new PostexQuoteCircuitBreaker(options, time, logger);

        var handler = new ScriptedHandler((req, _) =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/shipping/quotes")
            {
                return Task.FromResult(JsonResponse(
                    HttpStatusCode.BadRequest,
                    """{"invalid_fields":{"to_city_code":["invalid"]}}"""));
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"total_cost":1000,"value_added_service_price":100}"""));
        });
        var client = CreateClient(handler, options, breaker);

        for (var i = 0; i < 4; i++)
        {
            var r = await client.QuoteAsync(Request, default);
            Assert.Equal(PostexQuoteErrorCodes.InvalidInput, r.ErrorCode);
        }

        // Also test invalid input rejected before HTTP.
        var badOrigin = await client.QuoteAsync(Request with { DestinationCityCode = 0 }, default);
        Assert.Equal(PostexQuoteErrorCodes.InvalidInput, badOrigin.ErrorCode);

        // Healthy origin still succeeds because circuit stayed closed.
        var healthyHandler = new ScriptedHandler((_, _) =>
            Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"total_cost":2000,"value_added_service_price":200,"excluded_services":{}}""")));
        var healthyClient = CreateClient(healthyHandler, options, breaker);
        var healthy = await healthyClient.QuoteAsync(Request with { FromCityCode = 123 }, default);

        Assert.True(healthy.IsSuccess);
        Assert.Equal(1, healthyHandler.Calls);
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task HalfOpenAllowsOnlyOneConcurrentProbeAndFailsFastForOthers()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var options = CreateOptions(failureThreshold: 1, breakSeconds: 30);
        var breaker = new PostexQuoteCircuitBreaker(options, time);

        breaker.RecordFailure(PostexQuoteErrorCodes.ServiceUnavailable, isProbe: false);
        time.Advance(TimeSpan.FromSeconds(30));

        var probeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseProbe = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var handler = new ScriptedHandler(async (_, _) =>
        {
            probeStarted.SetResult();
            await releaseProbe.Task;
            return JsonResponse(HttpStatusCode.OK, """{"total_cost":1500,"value_added_service_price":300,"excluded_services":{}}""");
        });
        var client = CreateClient(handler, options, breaker);

        var probeTask = client.QuoteAsync(Request, default);
        await probeStarted.Task;

        var concurrentTasks = Enumerable.Range(0, 5)
            .Select(_ => client.QuoteAsync(Request, default))
            .ToArray();

        var concurrentResults = await Task.WhenAll(concurrentTasks);
        Assert.All(concurrentResults, r =>
        {
            Assert.False(r.IsSuccess);
            Assert.Equal(PostexQuoteErrorCodes.ServiceUnavailable, r.ErrorCode);
        });
        Assert.Equal(1, handler.Calls);

        releaseProbe.SetResult();
        var probeResult = await probeTask;
        Assert.True(probeResult.IsSuccess);
    }

    [Fact]
    public async Task CallerCancellationReleasesHalfOpenProbeSlot()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 12, 0, 0, TimeSpan.Zero));
        var options = CreateOptions(failureThreshold: 1, breakSeconds: 30);
        var breaker = new PostexQuoteCircuitBreaker(options, time);

        breaker.RecordFailure(PostexQuoteErrorCodes.Timeout, isProbe: false);
        time.Advance(TimeSpan.FromSeconds(30));

        var callNumber = 0;
        var handler = new ScriptedHandler((_, ct) =>
        {
            callNumber++;
            if (callNumber == 1)
            {
                throw new OperationCanceledException(ct);
            }

            return Task.FromResult(JsonResponse(HttpStatusCode.OK, """{"total_cost":1200,"value_added_service_price":200,"excluded_services":{}}"""));
        });
        var client = CreateClient(handler, options, breaker);

        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.QuoteAsync(Request, cts.Token));

        // Next caller can still acquire the probe slot and recover.
        var recovered = await client.QuoteAsync(Request, default);
        Assert.True(recovered.IsSuccess);
        Assert.Equal(2, handler.Calls);
    }

    private static PostexOptions CreateOptions(int failureThreshold, int breakSeconds) =>
        new()
        {
            Enabled = true,
            ApiKey = SecretApiKey,
            TimeoutSeconds = 20,
            QuoteTimeoutSeconds = 3,
            QuoteCircuitFailureThreshold = failureThreshold,
            QuoteCircuitBreakSeconds = breakSeconds
        };

    private static PostexQuoteClient CreateClient(
        ScriptedHandler handler,
        PostexOptions options,
        PostexQuoteCircuitBreaker breaker) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") }, options, breaker);

    private static HttpResponseMessage JsonResponse(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private sealed class ScriptedHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => Volatile.Read(ref _calls);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Interlocked.Increment(ref _calls);
            return responder(request, ct);
        }
    }

    private sealed class FakeTimeProvider(DateTimeOffset startUtc) : TimeProvider
    {
        private DateTimeOffset _now = startUtc;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(new LogEntry(logLevel, eventId, formatter(state, exception)));
        }

        public sealed record LogEntry(LogLevel Level, EventId EventId, string Message);
    }
}
