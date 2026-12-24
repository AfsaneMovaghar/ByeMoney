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
                new(103, "p-dup-a", JsonElementFrom("4"), "استان تکراری الف"),
                new(107, "p-dup-b", JsonElementFrom("4"), "استان تکراری ب"),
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

        report.Summary.MatchedProvinces.Should().Be(2);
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
    public async Task Client_RejectsHttp206PartialContent_AndParserRejectsNon200Statuses()
    {
        const string validJson = """[{"id":1,"name":"تست","cities":[{"id":10,"name":"شهر تست"}]}]""";
        var logger = new CapturingLogger<PostexLocalityClient>();
        var client = new PostexLocalityClient(
            CreateHttpClient(_ => new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StringContent(validJson, Encoding.UTF8, "application/json")
            }),
            new PostexOptions { Enabled = true, ApiKey = "test-key" },
            logger);

        var clientResult = await client.FetchAllLocalitiesAsync(CancellationToken.None);
        clientResult.Outcome.Should().Be(PostexLocalityFetchOutcome.Failed);
        clientResult.HttpStatusCode.Should().Be(StatusCodes.Status206PartialContent);
        clientResult.Provinces.Should().BeNull();

        var parser206 = PostexLocalityParser.Parse(validJson, StatusCodes.Status206PartialContent);
        parser206.Outcome.Should().Be(PostexLocalityFetchOutcome.Failed);
        parser206.Provinces.Should().BeNull();

        var parser204 = PostexLocalityParser.Parse(validJson, StatusCodes.Status204NoContent);
        parser204.Outcome.Should().Be(PostexLocalityFetchOutcome.Failed);
    }

    [Fact]
    public void Parser_DoesNotEchoInvalidRawName_InStructuredIssues()
    {
        const string secretLikeValue = "secret-invalid-payload-value-that-exceeds-max-length-" +
            "0123456789012345678901234567890123456789012345678901234567890123456789012345678901234567890123456789";
        var json = $$"""[{"id":1,"name":"{{secretLikeValue}}","cities":[{"id":10,"name":"   "}]}]""";

        var result = PostexLocalityParser.Parse(json, StatusCodes.Status200OK);

        result.Outcome.Should().Be(PostexLocalityFetchOutcome.InvalidPayload);
        result.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.InvalidProvinceName && i.Name == null);
        result.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.InvalidCityName && i.Name == null);
        result.Issues.Should().NotContain(i => i.Message.Contains("secret-invalid-payload-value", StringComparison.Ordinal));
    }

    [Fact]
    public void ReconciliationService_RejectsContradictoryMissingAndAmbiguousProvinceRelations()
    {
        var target = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر متناقض"), new(11, "شهر استان ناموجود"), new(12, "شهر استان مبهم")]),
            new(2, "استان دو", [new(20, "شهر استان تکراری"), new(21, "شهر bootstrap")])
        };

        var snapshot = new StrapiLocalitySnapshotDto(
            Provinces:
            [
                new(101, "p-1", JsonElementFrom("1"), "استان یک"),
                new(102, "p-2", JsonElementFrom("2"), "استان دو"),
                new(102, "p-2-dup-id", JsonElementFrom("3"), "استان شناسه تکراری"),
                new(103, "p-4-dup-ext-a", JsonElementFrom("4"), "استان کد تکراری الف"),
                new(104, "p-4-dup-ext-b", JsonElementFrom("4"), "استان کد تکراری ب")
            ],
            Cities:
            [
                // provinceId=101 (ext 1) vs provinceExternalId=2 -> contradiction
                new(201, "c-10", JsonElementFrom("10"), "شهر متناقض", JsonElementFrom("2"), JsonElementFrom("101")),
                // provinceExternalId=99 does not exist in snapshot
                new(202, "c-11", JsonElementFrom("11"), "شهر استان ناموجود", JsonElementFrom("99"), null),
                // provinceId=102 is ambiguous (used by two province rows)
                new(203, "c-12", JsonElementFrom("12"), "شهر استان مبهم", null, JsonElementFrom("102")),
                // provinceExternalId=4 is duplicated in snapshot
                new(204, "c-20", JsonElementFrom("20"), "شهر استان تکراری", JsonElementFrom("4"), null),
                // bootstrap city with no province relation
                new(205, "c-21", JsonElementFrom("21"), "شهر bootstrap", null, null)
            ]);

        var report = new GeographyReconciliationService().Reconcile(target, snapshot);

        report.Summary.MatchedCities.Should().Be(0);
        report.Summary.PossibleStaticBootstrapCities.Should().Be(1);
        report.Items.Should().Contain(i => i.PostexCode == 10 && i.Category == StrapiReconciliationCategories.BrokenProvinceRelation);
        report.Items.Should().Contain(i => i.PostexCode == 11 && i.Category == StrapiReconciliationCategories.BrokenProvinceRelation);
        report.Items.Should().Contain(i => i.PostexCode == 12 && i.Category == StrapiReconciliationCategories.BrokenProvinceRelation);
        report.Items.Should().Contain(i => i.PostexCode == 20 && i.Category == StrapiReconciliationCategories.BrokenProvinceRelation);
        report.Items.Should().Contain(i => i.PostexCode == 21 && i.Category == StrapiReconciliationCategories.PossibleStaticBootstrapCity);
    }

    [Fact]
    public void Validator_ValidatesExpectedFingerprintFormat_WithCascadeStop()
    {
        var validator = new SyncGeographyCommandValidator();

        validator.Validate(new SyncGeographyCommand(true, null, null)).IsValid.Should().BeTrue();
        validator.Validate(new SyncGeographyCommand(false, new string('a', 64), null)).IsValid.Should().BeTrue();
        validator.Validate(new SyncGeographyCommand(false, "invalid", null)).IsValid.Should().BeFalse();
        validator.Validate(new SyncGeographyCommand(false, new string('z', 64), null)).IsValid.Should().BeFalse();
        validator.Validate(new SyncGeographyCommand(true, null, null, new GeographyReferenceCodesDto(ProvinceCodes: [0]))).IsValid.Should().BeFalse();
        validator.Validate(new SyncGeographyCommand(true, null, null, new GeographyReferenceCodesDto(CityCodes: [10, 10]))).IsValid.Should().BeFalse();
        validator.Validate(new SyncGeographyCommand(true, null, null, new GeographyReferenceCodesDto([1, 2], [10, 11]))).IsValid.Should().BeTrue();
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
            new FakeSender(Result<SyncGeographyOutcomeDto>.Success(new SyncGeographyOutcomeDto(
                IsBlocked: false,
                Report: sampleReport with
                {
                    DryRun = true,
                    Issues = [new GeographyIssueDto(GeographyIssueCodes.EmptyCitiesArray, GeographyEntityTypes.Province, 1, "الف", null, null, null, "خالی")]
                },
                FailureErrorCode: GeographySyncErrorCodes.InvalidPayload,
                FailureMessage: "invalid"))));
        var invalidResult = (await invalidController.Sync(null, CancellationToken.None))
            .Should().BeOfType<ObjectResult>().Which;
        invalidResult.StatusCode.Should().Be(StatusCodes.Status502BadGateway);
        invalidResult.Value.Should().BeOfType<GeographyErrorResponse>()
            .Which.Issues.Should().ContainSingle(i => i.Code == GeographyIssueCodes.EmptyCitiesArray);
    }

    [Fact]
    public void ApprovedDuplicateRules_LoadSuccessfully_AndIncludeOwnerConfirmedEntries()
    {
        var rules = PostexApprovedDuplicateCityRules.Default;

        rules.Should().NotBeEmpty();
        rules[166].CanonicalName.Should().Be("مشگین شهر");
        rules[179].CanonicalName.Should().Be("بوئین و میاندشت");
        rules[186].CanonicalName.Should().Be("شاهین شهر");
        rules[281].CanonicalName.Should().Be("نیشابور");
        rules[520].CanonicalName.Should().Be("علی آباد کتول");

        foreach (var rule in rules.Values)
        {
            rule.CityPostexCode.Should().BeGreaterThanOrEqualTo(1);
            rule.ProvincePostexCode.Should().BeGreaterThanOrEqualTo(1);
            rule.AllowedNames.Should().Contain(rule.CanonicalName);
        }
    }

    [Fact]
    public void Parser_DeduplicatesApprovedDuplicatePairs_RegardlessOfInputOrder_WithSameFingerprint()
    {
        const string orderA = """
        [
          {
            "id": 20,
            "name": "خراسان رضوی",
            "cities": [
              { "id": 281, "name": "قدمگاه" },
              { "id": 281, "name": "نیشابور" }
            ]
          },
          {
            "id": 7,
            "name": "گلستان",
            "cities": [
              { "id": 520, "name": "علی آباد" },
              { "id": 520, "name": "علی آباد کتول" }
            ]
          }
        ]
        """;

        const string orderB = """
        [
          {
            "id": 7,
            "name": "گلستان",
            "cities": [
              { "id": 520, "name": "علی آباد کتول" },
              { "id": 520, "name": "علی آباد" }
            ]
          },
          {
            "id": 20,
            "name": "خراسان رضوی",
            "cities": [
              { "id": 281, "name": "نیشابور" },
              { "id": 281, "name": "قدمگاه" }
            ]
          }
        ]
        """;

        var resultA = PostexLocalityParser.Parse(orderA, StatusCodes.Status200OK);
        var resultB = PostexLocalityParser.Parse(orderB, StatusCodes.Status200OK);

        resultA.Outcome.Should().Be(PostexLocalityFetchOutcome.Succeeded);
        resultB.Outcome.Should().Be(PostexLocalityFetchOutcome.Succeeded);
        resultA.ResolvedDuplicates.Should().HaveCount(2);
        resultB.ResolvedDuplicates.Should().HaveCount(2);

        var fpA = GeographyDatasetFingerprint.Compute(resultA.Provinces!);
        var fpB = GeographyDatasetFingerprint.Compute(resultB.Provinces!);
        fpA.Should().Be(fpB);

        var golestan = resultA.Provinces!.Single(p => p.PostexCode == 7);
        golestan.Cities.Should().ContainSingle(c => c.PostexCode == 520 && c.Name == "علی آباد کتول");

        var khorasan = resultA.Provinces!.Single(p => p.PostexCode == 20);
        khorasan.Cities.Should().ContainSingle(c => c.PostexCode == 281 && c.Name == "نیشابور");
    }

    [Fact]
    public void Parser_RejectsCrossProvinceDuplicate_UnexpectedName_MissingCanonical_AndExcessOccurrences()
    {
        const string crossProvince = """
        [
          { "id": 20, "name": "خراسان رضوی", "cities": [{ "id": 281, "name": "نیشابور" }] },
          { "id": 7, "name": "گلستان", "cities": [{ "id": 281, "name": "قدمگاه" }] }
        ]
        """;

        const string wrongProvince = """
        [
          { "id": 7, "name": "گلستان", "cities": [{ "id": 281, "name": "نیشابور" }, { "id": 281, "name": "قدمگاه" }] }
        ]
        """;

        const string unexpectedName = """
        [
          { "id": 20, "name": "خراسان رضوی", "cities": [{ "id": 281, "name": "نیشابور" }, { "id": 281, "name": "نام جدید" }] }
        ]
        """;

        const string missingCanonical = """
        [
          { "id": 20, "name": "خراسان رضوی", "cities": [{ "id": 281, "name": "قدمگاه" }, { "id": 281, "name": "قدمگاه" }] }
        ]
        """;

        const string excessRows = """
        [
          {
            "id": 20,
            "name": "خراسان رضوی",
            "cities": [
              { "id": 281, "name": "نیشابور" },
              { "id": 281, "name": "قدمگاه" },
              { "id": 281, "name": "نیشابور" }
            ]
          }
        ]
        """;

        foreach (var payload in new[] { crossProvince, wrongProvince, unexpectedName, missingCanonical, excessRows })
        {
            var result = PostexLocalityParser.Parse(payload, StatusCodes.Status200OK);
            result.Outcome.Should().Be(PostexLocalityFetchOutcome.InvalidPayload);
            result.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.DuplicateCityCode);
        }
    }

    [Fact]
    public void Parser_AllowsApprovedCodeWhenNoLongerDuplicated()
    {
        const string singleEntry = """
        [
          { "id": 20, "name": "خراسان رضوی", "cities": [{ "id": 281, "name": "نیشابور" }] }
        ]
        """;

        var result = PostexLocalityParser.Parse(singleEntry, StatusCodes.Status200OK);

        result.Outcome.Should().Be(PostexLocalityFetchOutcome.Succeeded);
        result.ResolvedDuplicates.Should().BeEmpty();
        result.Provinces![0].Cities.Should().ContainSingle(c => c.PostexCode == 281 && c.Name == "نیشابور");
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
