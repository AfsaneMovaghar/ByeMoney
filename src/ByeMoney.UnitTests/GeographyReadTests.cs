using System.Reflection;
using ByeMoney.API.Authentication;
using ByeMoney.API.Contracts.Geography;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Geography.Queries;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Identity.Constants;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace ByeMoney.UnitTests;

public sealed class GeographyReadTests
{
    private const string ValidStrapiKey = "strapi-geography-service-key-at-least-32-bytes";
    private const string ValidFrontendKey = "frontend-gateway-service-key-at-least-32-bytes";

    [Fact]
    public async Task ListAdminProvinces_ReturnsEmptyList_WhenNoData()
    {
        var store = new InMemoryGeographyStore([], []);
        var handler = new ListAdminProvincesQueryHandler(store);

        var result = await handler.Handle(new ListAdminProvincesQuery(), CancellationToken.None);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task ListAdminProvinces_OrdersDeterministicallyByPostexCodeThenId()
    {
        var p2 = Province.Create(ProvinceId.New(), "استان دو", 2);
        var p1 = Province.Create(ProvinceId.New(), "استان یک", 1);
        var store = new InMemoryGeographyStore([p2, p1], []);
        var handler = new ListAdminProvincesQueryHandler(store);

        var result = await handler.Handle(new ListAdminProvincesQuery(), CancellationToken.None);

        result.Select(x => x.PostexCode).Should().Equal(1, 2);
        result.Select(x => x.Id).Should().Equal(p1.Id.Value, p2.Id.Value);
    }

    [Fact]
    public async Task ListAdminProvinceCities_ReturnsNotFound_WhenProvinceMissing()
    {
        var store = new InMemoryGeographyStore([], []);
        var handler = new ListAdminProvinceCitiesQueryHandler(store);

        var result = await handler.Handle(new ListAdminProvinceCitiesQuery(Guid.NewGuid()), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Status.Should().Be(ResultStatus.NotFound);
        result.ErrorCode.Should().Be(GeographyReadErrorCodes.ProvinceNotFound);
    }

    [Fact]
    public async Task ListAdminProvinceCities_ReturnsEmpty_WhenProvinceHasNoCities()
    {
        var province = Province.Create(ProvinceId.New(), "استان خالی", 1);
        var store = new InMemoryGeographyStore([province], []);
        var handler = new ListAdminProvinceCitiesQueryHandler(store);

        var result = await handler.Handle(new ListAdminProvinceCitiesQuery(province.Id.Value), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().BeEmpty();
    }

    [Fact]
    public async Task ListAdminProvinceCities_SeparatesCitiesByProvince_AndOrdersByPostexCode()
    {
        var p1 = Province.Create(ProvinceId.New(), "آذربایجان شرقی", 1);
        var p2 = Province.Create(ProvinceId.New(), "تهران", 2);
        var c102 = City.Create(CityId.New(), p1.Id, "مراغه", 102);
        var c101 = City.Create(CityId.New(), p1.Id, "تبریز", 101);
        var c201 = City.Create(CityId.New(), p2.Id, "تهران", 201);

        var store = new InMemoryGeographyStore([p1, p2], [c102, c201, c101]);
        var handler = new ListAdminProvinceCitiesQueryHandler(store);

        var result = await handler.Handle(new ListAdminProvinceCitiesQuery(p1.Id.Value), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().HaveCount(2);
        result.Value.Select(c => c.PostexCode).Should().Equal(101, 102);
        result.Value.Should().OnlyContain(c => c.ProvinceId == p1.Id.Value && c.ProvincePostexCode == 1);
    }

    [Fact]
    public async Task ListAdminProvinceCitiesValidator_RejectsEmptyGuid()
    {
        var validator = new ListAdminProvinceCitiesQueryValidator();

        var validation = await validator.ValidateAsync(new ListAdminProvinceCitiesQuery(Guid.Empty));

        validation.IsValid.Should().BeFalse();
        validation.Errors.Should().Contain(e => e.ErrorCode == GeographyReadErrorCodes.InvalidProvinceId);
    }

    [Fact]
    public async Task GetGeographyDataset_ReturnsConflict_WhenDatabaseIsEmpty()
    {
        var store = new InMemoryGeographyStore([], []);
        var handler = new GetGeographyDatasetQueryHandler(store);

        var result = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(GeographyReadErrorCodes.DatasetEmpty);
    }

    [Fact]
    public async Task GetGeographyDataset_ReturnsInconsistent_WhenProvinceHasNoCities()
    {
        var p1 = Province.Create(ProvinceId.New(), "استان یک", 1);
        var p2 = Province.Create(ProvinceId.New(), "استان بدون شهر", 2);
        var c1 = City.Create(CityId.New(), p1.Id, "شهر یک", 10);
        var store = new InMemoryGeographyStore([p1, p2], [c1]);
        var handler = new GetGeographyDatasetQueryHandler(store);

        var result = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(GeographyReadErrorCodes.DatasetInconsistent);
    }

    [Fact]
    public async Task GetGeographyDataset_ReturnsInconsistent_WhenCityReferencesUnknownProvince()
    {
        var p1 = Province.Create(ProvinceId.New(), "استان یک", 1);
        var c1 = City.Create(CityId.New(), p1.Id, "شهر یک", 10);
        var orphan = City.Create(CityId.New(), ProvinceId.New(), "شهر یتیم", 11);
        var store = new InMemoryGeographyStore([p1], [c1, orphan]);
        var handler = new GetGeographyDatasetQueryHandler(store);

        var result = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(GeographyReadErrorCodes.DatasetInconsistent);
    }

    [Fact]
    public async Task GetGeographyDataset_ReturnsInconsistent_WhenDuplicatePostexCodesExist()
    {
        var p1 = Province.Create(ProvinceId.New(), "استان یک", 1);
        var c1 = City.Create(CityId.New(), p1.Id, "شهر یک", 10);
        var c2 = City.Create(CityId.New(), p1.Id, "شهر تکراری", 10);
        var store = new InMemoryGeographyStore([p1], [c1, c2]);
        var handler = new GetGeographyDatasetQueryHandler(store);

        var result = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(GeographyReadErrorCodes.DatasetInconsistent);
    }

    [Fact]
    public async Task GetGeographyDataset_MatchesStageBFingerprint_IsStable_AndChangesOnUpdate()
    {
        var p2 = Province.Create(ProvinceId.New(), "تهران", 2);
        var p1 = Province.Create(ProvinceId.New(), "آذربایجان شرقی", 1);
        var c20 = City.Create(CityId.New(), p2.Id, "تهران", 20);
        var c11 = City.Create(CityId.New(), p1.Id, "مراغه", 11);
        var c10 = City.Create(CityId.New(), p1.Id, "تبریز", 10);

        var expectedFingerprint = GeographyDatasetFingerprint.Compute([
            new PostexProvinceDto(1, "آذربایجان شرقی", [new(10, "تبریز"), new(11, "مراغه")]),
            new PostexProvinceDto(2, "تهران", [new(20, "تهران")])
        ]);

        var store = new InMemoryGeographyStore([p2, p1], [c20, c11, c10]);
        var handler = new GetGeographyDatasetQueryHandler(store);

        var first = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);
        var second = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        first.Value.SchemaVersion.Should().Be("1");
        first.Value.ProvinceCount.Should().Be(2);
        first.Value.CityCount.Should().Be(3);
        first.Value.DatasetFingerprint.Should().Be(expectedFingerprint);
        second.Value.DatasetFingerprint.Should().Be(first.Value.DatasetFingerprint);
        first.Value.Provinces.Select(p => p.PostexCode).Should().Equal(1, 2);
        first.Value.Cities.Select(c => c.PostexCode).Should().Equal(10, 11, 20);

        c11.UpdateName("مراغه جدید");
        var afterUpdate = await handler.Handle(new GetGeographyDatasetQuery(), CancellationToken.None);
        afterUpdate.IsSuccess.Should().BeTrue();
        afterUpdate.Value.DatasetFingerprint.Should().NotBe(first.Value.DatasetFingerprint);
    }

    [Fact]
    public void Fingerprint_KnownVector_IsDeterministic()
    {
        var fingerprint = GeographyDatasetFingerprint.Compute([
            new PostexProvinceDto(2, "تهران", [new(20, "تهران")]),
            new PostexProvinceDto(1, "آذربایجان شرقی", [new(11, "مراغه"), new(10, "تبریز")])
        ]);

        fingerprint.Should().HaveLength(64);
        fingerprint.Should().Be("8ddb6d82eb427c62d54e2ae315aa56207c26636de99b583b2fb604e389bd9d2b");
    }

    [Fact]
    public void StrapiServiceKeyFilter_AcceptsOnlyValidStrapiKey()
    {
        var logger = new CapturingLogger<StrapiServiceKeyFilter>();
        var filter = CreateStrapiFilter(ValidStrapiKey, ValidFrontendKey, logger);
        var context = CreateAuthContext(ValidStrapiKey);

        filter.OnAuthorization(context);

        context.Result.Should().BeNull();
        logger.Entries.Should().NotContain(e => e.Contains(ValidStrapiKey, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("wrong-key-value-with-at-least-32-bytes-here")]
    [InlineData(ValidFrontendKey)]
    public void StrapiServiceKeyFilter_RejectsMissingEmptyInvalidAndFrontendKeys(string? provided)
    {
        var logger = new CapturingLogger<StrapiServiceKeyFilter>();
        var filter = CreateStrapiFilter(ValidStrapiKey, ValidFrontendKey, logger);
        var context = CreateAuthContext(provided);

        filter.OnAuthorization(context);

        var unauthorized = context.Result.Should().BeOfType<UnauthorizedObjectResult>().Subject;
        var error = unauthorized.Value.Should().BeOfType<GeographyErrorResponse>().Subject;
        error.ErrorCode.Should().Be(GeographyReadErrorCodes.ServiceUnauthorized);
        logger.Entries.Should().NotContain(e => e.Contains(ValidStrapiKey, StringComparison.Ordinal));
        logger.Entries.Should().NotContain(e => e.Contains(ValidFrontendKey, StringComparison.Ordinal));
    }

    [Fact]
    public void StrapiServiceKeyFilter_RejectsMultiValueHeader()
    {
        var logger = new CapturingLogger<StrapiServiceKeyFilter>();
        var filter = CreateStrapiFilter(ValidStrapiKey, ValidFrontendKey, logger);
        var context = CreateAuthContext();
        context.HttpContext.Request.Headers["X-Service-Key"] = new StringValues([ValidStrapiKey, ValidStrapiKey]);

        filter.OnAuthorization(context);

        context.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    [Fact]
    public void StrapiServiceKeyFilter_RejectsShortConfiguredKey()
    {
        const string shortKey = "short-key";
        var logger = new CapturingLogger<StrapiServiceKeyFilter>();
        var filter = CreateStrapiFilter(shortKey, ValidFrontendKey, logger);
        var context = CreateAuthContext(shortKey);

        filter.OnAuthorization(context);

        context.Result.Should().BeOfType<UnauthorizedObjectResult>();
    }

    [Fact]
    public void StrapiServiceKeyFilter_ClosesRoute_WhenStrapiAndFrontendKeysAreEqual()
    {
        var logger = new CapturingLogger<StrapiServiceKeyFilter>();
        var filter = CreateStrapiFilter(ValidStrapiKey, ValidStrapiKey, logger);
        var context = CreateAuthContext(ValidStrapiKey);

        filter.OnAuthorization(context);

        var unauthorized = context.Result.Should().BeOfType<UnauthorizedObjectResult>().Subject;
        var error = unauthorized.Value.Should().BeOfType<GeographyErrorResponse>().Subject;
        error.ErrorCode.Should().Be(GeographyReadErrorCodes.ServiceUnauthorized);
        logger.Entries.Should().Contain(e => e.Contains(StrapiServiceKeyFilter.StrapiKeyName, StringComparison.Ordinal));
        logger.Entries.Should().NotContain(e => e.Contains(ValidStrapiKey, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AdminGeographyController_ListCities_Returns400_ForInvalidFormatAndEmptyGuid()
    {
        var controller = new AdminGeographyController(new NeverCalledSender());

        var invalidFormat = await controller.ListCities("not-a-guid", CancellationToken.None);
        var emptyGuid = await controller.ListCities(Guid.Empty.ToString(), CancellationToken.None);

        var bad1 = invalidFormat.Should().BeOfType<BadRequestObjectResult>().Subject;
        bad1.Value.Should().BeOfType<GeographyErrorResponse>()
            .Which.ErrorCode.Should().Be(GeographyReadErrorCodes.InvalidProvinceId);

        var bad2 = emptyGuid.Should().BeOfType<BadRequestObjectResult>().Subject;
        bad2.Value.Should().BeOfType<GeographyErrorResponse>()
            .Which.ErrorCode.Should().Be(GeographyReadErrorCodes.InvalidProvinceId);
    }

    [Fact]
    public void Controllers_HaveExpectedAuthorizationAttributes()
    {
        var adminAuth = typeof(AdminGeographyController).GetCustomAttribute<AuthorizeAttribute>();
        adminAuth.Should().NotBeNull();
        adminAuth!.Policy.Should().Be(PolicyNames.RequireCoursesManage);

        var datasetMethod = typeof(GeographyIntegrationController).GetMethod(nameof(GeographyIntegrationController.GetDataset));
        datasetMethod.Should().NotBeNull();
        var serviceFilter = datasetMethod!.GetCustomAttribute<ServiceFilterAttribute>();
        serviceFilter.Should().NotBeNull();
        serviceFilter!.ServiceType.Should().Be(typeof(StrapiServiceKeyFilter));
    }

    private static StrapiServiceKeyFilter CreateStrapiFilter(
        string? strapiKey,
        string? frontendKey,
        ILogger<StrapiServiceKeyFilter> logger)
    {
        var values = new Dictionary<string, string?>();
        if (strapiKey is not null)
        {
            values[StrapiServiceKeyFilter.StrapiKeyName] = strapiKey;
        }

        if (frontendKey is not null)
        {
            values[StrapiServiceKeyFilter.FrontendKeyName] = frontendKey;
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(values)
            .Build();

        return new StrapiServiceKeyFilter(configuration, logger);
    }

    private static AuthorizationFilterContext CreateAuthContext(string? providedKey = null)
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Path = "/api/integrations/geography/v1/dataset";
        if (providedKey is not null)
        {
            httpContext.Request.Headers["X-Service-Key"] = providedKey;
        }

        var actionContext = new ActionContext(httpContext, new RouteData(), new ActionDescriptor());
        return new AuthorizationFilterContext(actionContext, []);
    }

    private sealed class InMemoryGeographyStore(
        IReadOnlyList<Province> provinces,
        IReadOnlyList<City> cities) : IGeographyStore
    {
        public Task<IReadOnlyList<Province>> GetAllProvincesAsync(CancellationToken ct) =>
            Task.FromResult(provinces);

        public Task<IReadOnlyList<City>> GetAllCitiesAsync(CancellationToken ct) =>
            Task.FromResult(cities);

        public Task<IReadOnlyList<Province>> GetAllProvincesReadOnlyAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Province>>(provinces.OrderBy(p => p.PostexCode).ThenBy(p => p.Id.Value).ToArray());

        public Task<Province?> GetProvinceByIdReadOnlyAsync(ProvinceId provinceId, CancellationToken ct) =>
            Task.FromResult(provinces.FirstOrDefault(p => p.Id == provinceId));

        public Task<City?> GetCityByIdReadOnlyAsync(CityId cityId, CancellationToken ct) =>
            Task.FromResult(cities.FirstOrDefault(c => c.Id == cityId));

        public Task<IReadOnlyList<City>> GetCitiesByProvinceIdReadOnlyAsync(ProvinceId provinceId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<City>>(cities
                .Where(c => c.ProvinceId == provinceId)
                .OrderBy(c => c.PostexCode)
                .ThenBy(c => c.Id.Value)
                .ToArray());

        public Task<IReadOnlyList<City>> GetCitiesByIdsReadOnlyAsync(IReadOnlyCollection<CityId> cityIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<City>>(cities.Where(c => cityIds.Contains(c.Id)).ToArray());

        public Task<IReadOnlyList<Province>> GetProvincesByIdsReadOnlyAsync(IReadOnlyCollection<ProvinceId> provinceIds, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<Province>>(provinces.Where(p => provinceIds.Contains(p.Id)).ToArray());

        public Task<IReadOnlyList<City>> GetAllCitiesReadOnlyAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<City>>(cities.OrderBy(c => c.PostexCode).ThenBy(c => c.Id.Value).ToArray());

        public Task<GeographyDatasetSnapshot> GetDatasetSnapshotAsync(CancellationToken ct) =>
            Task.FromResult(new GeographyDatasetSnapshot(provinces, cities));

        public void AddProvince(Province province) => throw new NotSupportedException();

        public void AddCity(City city) => throw new NotSupportedException();

        public Task<Result<T>> ExecuteSerializableAsync<T>(Func<Task<Result<T>>> operation, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<GeographySaveResult> SaveChangesAsync(CancellationToken ct) =>
            throw new NotSupportedException();
    }

    private sealed class NeverCalledSender : ISender
    {
        public Task<TResponse> Send<TResponse>(IRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("MediatR should not be invoked for invalid provinceId.");

        public Task Send<TRequest>(TRequest request, CancellationToken cancellationToken = default) where TRequest : IRequest =>
            throw new InvalidOperationException("MediatR should not be invoked.");

        public Task<object?> Send(object request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("MediatR should not be invoked.");

        public IAsyncEnumerable<TResponse> CreateStream<TResponse>(IStreamRequest<TResponse> request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IAsyncEnumerable<object?> CreateStream(object request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add(formatter(state, exception));
        }
    }
}
