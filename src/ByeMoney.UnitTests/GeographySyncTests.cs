using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.API.Contracts.Geography;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Geography.Commands;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Infrastructure.Modules.PostexIntegration;
using ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace ByeMoney.UnitTests;

public sealed class GeographySyncTests
{
    [Fact]
    public void Parser_ParsesValidPayload_AndAllowsSameCodeAcrossProvinceAndCity()
    {
        const string json = """
        [
          {
            "id": 1,
            "name": "  استان نمونه  ",
            "cities": [
              { "id": 1, "name": "  شهر یک  " },
              { "id": 10, "name": "شهر دو" }
            ]
          }
        ]
        """;

        var result = PostexLocalityParser.Parse(json, StatusCodes.Status200OK);

        result.Outcome.Should().Be(PostexLocalityFetchOutcome.Succeeded);
        result.Provinces.Should().HaveCount(1);
        result.Provinces![0].PostexCode.Should().Be(1);
        result.Provinces[0].Name.Should().Be("استان نمونه");
        result.Provinces[0].Cities.Should().HaveCount(2);
        result.Provinces[0].Cities[0].Should().Be(new PostexCityDto(1, "شهر یک"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{not-json")]
    [InlineData("{}")]
    [InlineData("[]")]
    public void Parser_RejectsEmptyInvalidOrEmptyRootPayload(string body)
    {
        var result = PostexLocalityParser.Parse(body, StatusCodes.Status200OK);

        result.Outcome.Should().Be(PostexLocalityFetchOutcome.InvalidPayload);
        result.Provinces.Should().BeNull();
        result.Issues.Should().NotBeEmpty();
    }

    [Fact]
    public void Parser_RejectsMissingOrEmptyCitiesArray_WithoutSkipping()
    {
        const string missingCities = """[{ "id": 1, "name": "الف" }]""";
        const string emptyCities = """[{ "id": 1, "name": "الف", "cities": [] }]""";

        var missingResult = PostexLocalityParser.Parse(missingCities, StatusCodes.Status200OK);
        var emptyResult = PostexLocalityParser.Parse(emptyCities, StatusCodes.Status200OK);

        missingResult.Outcome.Should().Be(PostexLocalityFetchOutcome.InvalidPayload);
        missingResult.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.MissingCitiesArray);

        emptyResult.Outcome.Should().Be(PostexLocalityFetchOutcome.InvalidPayload);
        emptyResult.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.EmptyCitiesArray);
    }

    [Fact]
    public void Parser_RejectsDuplicateInvalidCodesAndInvalidNames_WithoutSilentSkip()
    {
        const string json = """
        [
          {
            "id": 1,
            "name": "الف",
            "cities": [
              { "id": 10, "name": "شهر یک" },
              { "id": 10, "name": "شهر تکراری" },
              { "id": "11", "name": "کد رشته‌ای" },
              { "id": 12.5, "name": "کد اعشاری" },
              { "id": 0, "name": "کد صفر" },
              { "id": 13, "name": "   " }
            ]
          },
          {
            "id": 1,
            "name": "استان تکراری",
            "cities": [{ "id": 14, "name": "شهر چهار" }]
          }
        ]
        """;

        var result = PostexLocalityParser.Parse(json, StatusCodes.Status200OK);

        result.Outcome.Should().Be(PostexLocalityFetchOutcome.InvalidPayload);
        result.Issues.Select(i => i.Code).Should().Contain(new[]
        {
            GeographyIssueCodes.DuplicateCityCode,
            GeographyIssueCodes.InvalidCityCode,
            GeographyIssueCodes.InvalidCityName,
            GeographyIssueCodes.DuplicateProvinceCode
        });
    }

    [Fact]
    public void DatasetFingerprint_IsOrderIndependentAndSensitiveToChanges()
    {
        var firstOrder = new List<PostexProvinceDto>
        {
            new(2, "ب", [new(20, "دو"), new(10, "یک")]),
            new(1, "الف", [new(30, "سه")])
        };

        var secondOrder = new List<PostexProvinceDto>
        {
            new(1, "الف", [new(30, "سه")]),
            new(2, "ب", [new(10, "یک"), new(20, "دو")])
        };

        var renamed = new List<PostexProvinceDto>
        {
            new(1, "الف", [new(30, "سه")]),
            new(2, "ب", [new(10, "یک تغییریافته"), new(20, "دو")])
        };

        GeographyDatasetFingerprint.Compute(firstOrder)
            .Should().Be(GeographyDatasetFingerprint.Compute(secondOrder));
        GeographyDatasetFingerprint.Compute(firstOrder)
            .Should().NotBe(GeographyDatasetFingerprint.Compute(renamed));
    }

    [Fact]
    public async Task Client_DoesNotCallHttpWhenDisabledOrMissingApiKey()
    {
        var called = false;
        var handler = new StubHttpMessageHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK);
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://example.test/") };
        var logger = new CapturingLogger<PostexLocalityClient>();

        var client = new PostexLocalityClient(http, new PostexOptions { Enabled = false, ApiKey = "secret-key" }, logger);
        var result = await client.FetchAllLocalitiesAsync(CancellationToken.None);

        called.Should().BeFalse();
        result.Outcome.Should().Be(PostexLocalityFetchOutcome.NotConfigured);
        logger.Messages.Should().NotContain(m => m.Contains("secret-key", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Client_HandlesHttpFailureTimeoutAndNetworkOutage_WithoutLoggingSecrets()
    {
        const string secretKey = "SUPER_SECRET_POSTEX_KEY";
        const string rawBody = "raw-upstream-secret-diagnostic";
        var options = new PostexOptions { Enabled = true, ApiKey = secretKey };

        // HTTP 500
        var logger500 = new CapturingLogger<PostexLocalityClient>();
        var client500 = new PostexLocalityClient(
            CreateHttpClient(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(rawBody)
            }),
            options,
            logger500);
        var result500 = await client500.FetchAllLocalitiesAsync(CancellationToken.None);
        result500.Outcome.Should().Be(PostexLocalityFetchOutcome.Failed);
        result500.HttpStatusCode.Should().Be(StatusCodes.Status500InternalServerError);
        logger500.Messages.Should().NotContain(m => m.Contains(secretKey) || m.Contains(rawBody));

        // Timeout
        var loggerTimeout = new CapturingLogger<PostexLocalityClient>();
        var clientTimeout = new PostexLocalityClient(
            CreateHttpClient(_ => throw new TaskCanceledException("timeout")),
            options,
            loggerTimeout);
        var resultTimeout = await clientTimeout.FetchAllLocalitiesAsync(CancellationToken.None);
        resultTimeout.Outcome.Should().Be(PostexLocalityFetchOutcome.Timeout);
        loggerTimeout.Messages.Should().NotContain(m => m.Contains(secretKey));

        // Network outage
        var loggerNetwork = new CapturingLogger<PostexLocalityClient>();
        var clientNetwork = new PostexLocalityClient(
            CreateHttpClient(_ => throw new HttpRequestException("connection refused")),
            options,
            loggerNetwork);
        var resultNetwork = await clientNetwork.FetchAllLocalitiesAsync(CancellationToken.None);
        resultNetwork.Outcome.Should().Be(PostexLocalityFetchOutcome.Failed);
        loggerNetwork.Messages.Should().NotContain(m => m.Contains(secretKey));
    }

    [Fact]
    public async Task Client_UsesExpectedLocalitiesEndpointPath()
    {
        Uri? capturedUri = null;
        var client = new PostexLocalityClient(
            CreateHttpClient(request =>
            {
                capturedUri = request.RequestUri;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """[{"id":1,"name":"تست","cities":[{"id":10,"name":"شهر تست"}]}]""",
                        Encoding.UTF8,
                        "application/json")
                };
            }),
            new PostexOptions { Enabled = true, ApiKey = "test-key" },
            new CapturingLogger<PostexLocalityClient>());

        var result = await client.FetchAllLocalitiesAsync(CancellationToken.None);

        result.Outcome.Should().Be(PostexLocalityFetchOutcome.Succeeded);
        capturedUri!.PathAndQuery.Should().Be("/api/v1/locality/cities/all");
    }

    [Fact]
    public void ReconciliationService_ReportsAllRequiredCategories_WithoutFuzzyMatching()
    {
        var target = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر منطبق"), new(11, "شهر تغییرنام"), new(12, "شهر مغایر استان"), new(13, "فقط در بای‌مانی")]),
            new(2, "استان دو", [new(14, "شهر بدون استان در استرپی")]),
            new(3, "استان سه", [new(15, "شهر استان سه")])
        };

        var snapshot = new StrapiLocalitySnapshotDto(
            Provinces:
            [
                new(101, "p-1", JsonElementFrom("1"), "استان یک"),
                new(102, "p-2", JsonElementFrom("2"), "استان دو"),
                new(103, "p-dup", JsonElementFrom("2"), "استان تکراری"),
                new(106, "p-3", JsonElementFrom("3"), "استان سه قدیم"),
                new(104, "p-bad", JsonElementFrom("\"bad\""), "استان نامعتبر"),
                new(105, "p-only", JsonElementFrom("99"), "فقط در استرپی")
            ],
            Cities:
            [
                new(201, "c-10", JsonElementFrom("10"), "شهر منطبق", JsonElementFrom("1"), null),
                new(202, "c-11", JsonElementFrom("11"), "نام قدیمی", null, JsonElementFrom("101")),
                new(203, "c-12", JsonElementFrom("12"), "شهر مغایر استان", JsonElementFrom("2"), null),
                new(204, "c-14", JsonElementFrom("14"), "شهر بدون استان در استرپی", null, null),
                new(205, "c-dup", JsonElementFrom("10"), "شهر تکراری", JsonElementFrom("1"), null),
                new(206, "c-bad", JsonElementFrom("0"), "شهر کد صفر", JsonElementFrom("1"), null),
                new(207, "c-only", JsonElementFrom("888"), "شهر فقط در استرپی", JsonElementFrom("99"), null),
                new(208, "c-15", JsonElementFrom("15"), "شهر استان سه", JsonElementFrom("3"), null)
            ]);

        var service = new GeographyReconciliationService();
        var report = service.Reconcile(target, snapshot);

        report.Summary.MatchedProvinces.Should().Be(1);
        report.Summary.ProvinceNameDifferences.Should().Be(1);
        report.Summary.ProvincesOnlyInStrapi.Should().Be(1);
        report.Summary.MatchedCities.Should().Be(1);
        report.Summary.CityNameDifferences.Should().Be(1);
        report.Summary.CityProvinceMismatches.Should().Be(1);
        report.Summary.CitiesOnlyInByeMoney.Should().Be(1);
        report.Summary.CitiesOnlyInStrapi.Should().Be(1);
        report.Summary.PossibleStaticBootstrapCities.Should().Be(1);
        report.Summary.InvalidOrDuplicateCodes.Should().Be(4);
    }

    [Fact]
    public void Validator_ValidatesExpectedFingerprintFormat_WithCascadeStop()
    {
        var validator = new SyncGeographyCommandValidator();

        validator.Validate(new SyncGeographyCommand(true, null, null)).IsValid.Should().BeTrue();
        validator.Validate(new SyncGeographyCommand(false, new string('a', 64), null)).IsValid.Should().BeTrue();
        validator.Validate(new SyncGeographyCommand(false, "invalid", null)).IsValid.Should().BeFalse();
        validator.Validate(new SyncGeographyCommand(false, new string('z', 64), null)).IsValid.Should().BeFalse();
    }

    [Fact]
    public void Controller_EnforcesRequireCoursesManagePolicy_DefaultsDryRunTrue_AndMapsErrorStatuses()
    {
        var authorizeAttr = typeof(AdminGeographyController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .Cast<AuthorizeAttribute>()
            .Single();
        authorizeAttr.Policy.Should().Be(PolicyNames.RequireCoursesManage);

        var defaultRequest = new SyncGeographyApiRequest();
        defaultRequest.DryRun.Should().BeTrue();
    }

    [Fact]
    public async Task Controller_MapsBlockedNotConfiguredTimeoutAndInvalidPayloadToExpectedHttpStatuses()
    {
        var sampleReport = new SyncGeographyReportDto(
            DryRun: false,
            Applied: false,
            DatasetFingerprint: new string('a', 64),
            Provinces: new GeographyEntitySyncCounts(0, 0, 0, 1),
            Cities: new GeographyEntitySyncCounts(0, 0, 0, 0),
            Issues: [],
            StrapiReconciliation: null);

        var blockedController = new AdminGeographyController(
            new FakeSender(Result<SyncGeographyOutcomeDto>.Success(new SyncGeographyOutcomeDto(true, sampleReport))));
        var blockedResult = await blockedController.Sync(new SyncGeographyApiRequest(DryRun: false), CancellationToken.None);
        blockedResult.Should().BeOfType<ConflictObjectResult>();

        var notConfiguredController = new AdminGeographyController(
            new FakeSender(Result<SyncGeographyOutcomeDto>.Failure("err", GeographySyncErrorCodes.NotConfigured)));
        (await notConfiguredController.Sync(null, CancellationToken.None))
            .Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status503ServiceUnavailable);

        var timeoutController = new AdminGeographyController(
            new FakeSender(Result<SyncGeographyOutcomeDto>.Failure("err", GeographySyncErrorCodes.UpstreamTimeout)));
        (await timeoutController.Sync(null, CancellationToken.None))
            .Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status504GatewayTimeout);

        var invalidController = new AdminGeographyController(
            new FakeSender(Result<SyncGeographyOutcomeDto>.Failure("err", GeographySyncErrorCodes.InvalidPayload)));
        (await invalidController.Sync(null, CancellationToken.None))
            .Should().BeOfType<ObjectResult>().Which.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
    }

    private static HttpClient CreateHttpClient(Func<HttpRequestMessage, HttpResponseMessage> responder) =>
        new(new StubHttpMessageHandler(responder)) { BaseAddress = new Uri("https://example.test/") };

    private static JsonElement JsonElementFrom(string rawJson)
    {
        using var doc = JsonDocument.Parse(rawJson);
        return doc.RootElement.Clone();
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class FakeSender(Result<SyncGeographyOutcomeDto> result) : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            Task.FromResult((TResponse)(object)result);

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new NotSupportedException();

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
