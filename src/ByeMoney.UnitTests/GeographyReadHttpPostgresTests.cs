using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ByeMoney.API;
using ByeMoney.API.Authentication;
using ByeMoney.API.Controllers;
using ByeMoney.API.Middleware;
using ByeMoney.Application;
using ByeMoney.Application.Modules.Geography.Commands;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Identity.Permissions;
using ByeMoney.Domain.Modules.Identity.Roles;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Infrastructure;
using ByeMoney.Infrastructure.Modules.Geography.Persistence;
using ByeMoney.Infrastructure.Modules.Identity.Persistence.Permission;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace ByeMoney.UnitTests;

/// <summary>
/// آزمون‌های HTTP و PostgreSQL واقعی برای APIهای خواندن جغرافیا (SHIP-GEO-01-C / I20).
/// </summary>
public sealed class GeographyReadHttpPostgresTests : IAsyncLifetime
{
    private const string JwtSecret = "geography-read-http-tests-jwt-secret-32b";
    private const string JwtIssuer = "bye-money-tests-issuer";
    private const string JwtAudience = "bye-money-tests-audience";
    private const string StrapiServiceKey = "strapi-geo-read-http-test-key-32-bytes";
    private const string FrontendServiceKey = "frontend-geo-read-http-test-key-32-bytes";

    private readonly string _schema = "geo_read_http_" + Guid.NewGuid().ToString("N");
    private string _connectionString = null!;
    private DbContextOptions<ApplicationDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("BYEMONEY_CART_PG_TESTS") != "1")
        {
            return;
        }

        var adminConnection = Environment.GetEnvironmentVariable("BYEMONEY_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("BYEMONEY_TEST_CONNECTION_STRING is required for PostgreSQL tests.");

        await using (var connection = new NpgsqlConnection(adminConnection))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(adminConnection)
        {
            SearchPath = _schema,
            Pooling = false
        };
        _connectionString = builder.ConnectionString;

        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                _connectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema))
            .Options;

        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_connectionString))
        {
            return;
        }

        var adminConnection = Environment.GetEnvironmentVariable("BYEMONEY_TEST_CONNECTION_STRING")!;
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", connection);
        await command.ExecuteNonQueryAsync();
    }

    private ApplicationDbContext CreateDbContext() => new(_options);

    [CartPostgresFact]
    public async Task AllThreeEndpoints_EnforceAuthRoutingEmptyAndConsistentSnapshot()
    {
        var users = await SeedUsersAsync();
        var adminToken = CreateToken(users.AdminExternalId);
        var plainToken = CreateToken(users.PlainExternalId);

        await using var app = await StartAppAsync(StrapiServiceKey, FrontendServiceKey);
        using var client = CreateClient(app);

        // 1. Admin routes reject unauthenticated (401) and unauthorized (403).
        (await client.GetAsync("/api/admin/geography/provinces")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", plainToken);
        (await client.GetAsync("/api/admin/geography/provinces")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 2. Empty DB: admin returns 200 [], integration returns 409 GEOGRAPHY_DATASET_EMPTY.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var emptyProvinces = await client.GetAsync("/api/admin/geography/provinces");
        emptyProvinces.StatusCode.Should().Be(HttpStatusCode.OK);
        (await emptyProvinces.Content.ReadAsStringAsync()).Trim().Should().Be("[]");

        // Admin JWT alone must NOT authorize integration route.
        var jwtOnlyDataset = await client.GetAsync("/api/integrations/geography/v1/dataset");
        jwtOnlyDataset.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Frontend key must NOT authorize Strapi-only geography route.
        client.DefaultRequestHeaders.Authorization = null;
        using (var feRequest = new HttpRequestMessage(HttpMethod.Get, "/api/integrations/geography/v1/dataset"))
        {
            feRequest.Headers.Add("X-Service-Key", FrontendServiceKey);
            var feResponse = await client.SendAsync(feRequest);
            feResponse.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await ReadErrorCodeAsync(feResponse)).Should().Be(GeographyReadErrorCodes.ServiceUnauthorized);
        }

        // Valid Strapi key against empty DB -> 409 GEOGRAPHY_DATASET_EMPTY.
        using (var emptyDatasetRequest = new HttpRequestMessage(HttpMethod.Get, "/api/integrations/geography/v1/dataset"))
        {
            emptyDatasetRequest.Headers.Add("X-Service-Key", StrapiServiceKey);
            var emptyDatasetResponse = await client.SendAsync(emptyDatasetRequest);
            emptyDatasetResponse.StatusCode.Should().Be(HttpStatusCode.Conflict);
            emptyDatasetResponse.Headers.CacheControl?.NoStore.Should().BeTrue();
            (await ReadErrorCodeAsync(emptyDatasetResponse)).Should().Be(GeographyReadErrorCodes.DatasetEmpty);
        }

        // 3. Seed two provinces + three cities and verify routing, separation, and fingerprint.
        var p1 = Province.Create(ProvinceId.New(), "آذربایجان شرقی", 1);
        var p2 = Province.Create(ProvinceId.New(), "تهران", 2);
        var c10 = City.Create(CityId.New(), p1.Id, "تبریز", 10);
        var c11 = City.Create(CityId.New(), p1.Id, "مراغه", 11);
        var c20 = City.Create(CityId.New(), p2.Id, "تهران", 20);
        await using (var db = CreateDbContext())
        {
            db.Set<Province>().AddRange(p2, p1);
            db.Set<City>().AddRange(c20, c11, c10);
            await db.SaveChangesAsync();
        }

        var expectedUpdatedAt = c10.UpdatedAt;

        // Admin routing checks: invalid GUID -> 400 (NOT 404), Guid.Empty -> 400, unknown GUID -> 404.
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", adminToken);
        var badGuidResponse = await client.GetAsync("/api/admin/geography/provinces/not-a-guid/cities");
        badGuidResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(badGuidResponse)).Should().Be(GeographyReadErrorCodes.InvalidProvinceId);

        var emptyGuidResponse = await client.GetAsync($"/api/admin/geography/provinces/{Guid.Empty}/cities");
        emptyGuidResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(emptyGuidResponse)).Should().Be(GeographyReadErrorCodes.InvalidProvinceId);

        var missingProvinceResponse = await client.GetAsync($"/api/admin/geography/provinces/{Guid.NewGuid()}/cities");
        missingProvinceResponse.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await ReadErrorCodeAsync(missingProvinceResponse)).Should().Be(GeographyReadErrorCodes.ProvinceNotFound);

        var p1CitiesResponse = await client.GetAsync($"/api/admin/geography/provinces/{p1.Id.Value}/cities");
        p1CitiesResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await p1CitiesResponse.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetArrayLength().Should().Be(2);
            doc.RootElement[0].GetProperty("postexCode").GetInt32().Should().Be(10);
            doc.RootElement[0].GetProperty("provincePostexCode").GetInt32().Should().Be(1);
            doc.RootElement[1].GetProperty("postexCode").GetInt32().Should().Be(11);
        }

        // Valid Strapi dataset read.
        client.DefaultRequestHeaders.Authorization = null;
        var expectedFingerprint = GeographyDatasetFingerprint.Compute([
            new PostexProvinceDto(1, "آذربایجان شرقی", [new(10, "تبریز"), new(11, "مراغه")]),
            new PostexProvinceDto(2, "تهران", [new(20, "تهران")])
        ]);

        using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/integrations/geography/v1/dataset"))
        {
            request.Headers.Add("X-Service-Key", StrapiServiceKey);
            var response = await client.SendAsync(request);
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            response.Headers.CacheControl?.NoStore.Should().BeTrue();

            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = doc.RootElement;
            root.GetProperty("schemaVersion").GetString().Should().Be("1");
            root.GetProperty("datasetFingerprint").GetString().Should().Be(expectedFingerprint);
            root.GetProperty("provinceCount").GetInt32().Should().Be(2);
            root.GetProperty("cityCount").GetInt32().Should().Be(3);
            root.GetProperty("provinces").GetArrayLength().Should().Be(2);
            root.GetProperty("cities").GetArrayLength().Should().Be(3);
        }

        // Read operations must not mutate DB rows.
        await using (var verifyDb = CreateDbContext())
        {
            var reloaded = await verifyDb.Set<City>().AsNoTracking().SingleAsync(c => c.Id == c10.Id);
            reloaded.UpdatedAt.Should().Be(expectedUpdatedAt);
            (await verifyDb.Set<Province>().CountAsync()).Should().Be(2);
            (await verifyDb.Set<City>().CountAsync()).Should().Be(3);
        }
    }

    [CartPostgresFact]
    public async Task DatasetEndpoint_Returns500_WhenProvinceHasNoCities()
    {
        var p1 = Province.Create(ProvinceId.New(), "استان با شهر", 1);
        var p2 = Province.Create(ProvinceId.New(), "استان بدون شهر", 2);
        var c1 = City.Create(CityId.New(), p1.Id, "شهر یک", 10);

        await using (var db = CreateDbContext())
        {
            db.Set<Province>().AddRange(p1, p2);
            db.Set<City>().Add(c1);
            await db.SaveChangesAsync();
        }

        await using var app = await StartAppAsync(StrapiServiceKey, FrontendServiceKey);
        using var client = CreateClient(app);

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/integrations/geography/v1/dataset");
        request.Headers.Add("X-Service-Key", StrapiServiceKey);
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        (await ReadErrorCodeAsync(response)).Should().Be(GeographyReadErrorCodes.DatasetInconsistent);
    }

    [CartPostgresFact]
    public async Task DatasetSnapshot_NeverReturnsMixedState_DuringConcurrentSync()
    {
        var initial = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف")])
        };
        var updated = new List<PostexProvinceDto>
        {
            new(1, "استان یک ویرایش‌شده", [new(10, "شهر الف ویرایش‌شده"), new(11, "شهر ب جدید")]),
            new(2, "استان دو جدید", [new(20, "شهر ج جدید")])
        };

        var fpInitial = GeographyDatasetFingerprint.Compute(initial);
        var fpUpdated = GeographyDatasetFingerprint.Compute(updated);

        await using (var seedDb = CreateDbContext())
        {
            var handler = new SyncGeographyCommandHandler(
                new StaticPostexLocalityClient(initial),
                new GeographyStore(seedDb),
                new GeographyReconciliationService());
            var seeded = await handler.Handle(new SyncGeographyCommand(false, fpInitial, null), CancellationToken.None);
            seeded.IsSuccess.Should().BeTrue();
        }

        var syncTask = Task.Run(async () =>
        {
            await using var syncDb = CreateDbContext();
            var handler = new SyncGeographyCommandHandler(
                new StaticPostexLocalityClient(updated),
                new GeographyStore(syncDb),
                new GeographyReconciliationService());
            return await handler.Handle(new SyncGeographyCommand(false, fpUpdated, null), CancellationToken.None);
        });

        var observedFingerprints = new List<string>();
        var readTasks = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            await using var readDb = CreateDbContext();
            var handler = new ByeMoney.Application.Modules.Geography.Queries.GetGeographyDatasetQueryHandler(
                new GeographyStore(readDb));
            var result = await handler.Handle(
                new ByeMoney.Application.Modules.Geography.Queries.GetGeographyDatasetQuery(),
                CancellationToken.None);
            result.IsSuccess.Should().BeTrue();
            return result.Value.DatasetFingerprint;
        }));

        var syncResult = await syncTask;
        observedFingerprints.AddRange(await Task.WhenAll(readTasks));

        syncResult.IsSuccess.Should().BeTrue();
        observedFingerprints.Should().OnlyContain(fp => fp == fpInitial || fp == fpUpdated);
    }

    [CartPostgresFact]
    public async Task DryRun_DuringConcurrentSync_SeesConsistentSnapshotWithoutMutatingDb()
    {
        var initial = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف")])
        };
        var updated = new List<PostexProvinceDto>
        {
            new(1, "استان یک جدید", [new(10, "شهر الف جدید"), new(11, "شهر ب")]),
            new(2, "استان دو", [new(20, "شهر ج")])
        };

        await using (var seedDb = CreateDbContext())
        {
            var seeded = await new SyncGeographyCommandHandler(
                new StaticPostexLocalityClient(initial),
                new GeographyStore(seedDb),
                new GeographyReconciliationService())
                .Handle(new SyncGeographyCommand(false, GeographyDatasetFingerprint.Compute(initial), null), CancellationToken.None);
            seeded.IsSuccess.Should().BeTrue();
        }

        var syncTask = Task.Run(async () =>
        {
            await using var syncDb = CreateDbContext();
            return await new SyncGeographyCommandHandler(
                new StaticPostexLocalityClient(updated),
                new GeographyStore(syncDb),
                new GeographyReconciliationService())
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
        });

        var dryRunTask = Task.Run(async () =>
        {
            await using var dryDb = CreateDbContext();
            return await new SyncGeographyCommandHandler(
                new StaticPostexLocalityClient(updated),
                new GeographyStore(dryDb),
                new GeographyReconciliationService())
                .Handle(new SyncGeographyCommand(true, null, null), CancellationToken.None);
        });

        var syncResult = await syncTask;
        var dryRunResult = await dryRunTask;

        syncResult.IsSuccess.Should().BeTrue();
        dryRunResult.IsSuccess.Should().BeTrue();
        dryRunResult.Value.Report.DryRun.Should().BeTrue();
        dryRunResult.Value.Report.Applied.Should().BeFalse();

        // Depending on snapshot timing, dry-run saw either the complete initial state or the complete updated state.
        var sawInitial = dryRunResult.Value.Report.Provinces == new GeographyEntitySyncCounts(1, 1, 0, 0) &&
                         dryRunResult.Value.Report.Cities == new GeographyEntitySyncCounts(2, 1, 0, 0);
        var sawUpdated = dryRunResult.Value.Report.Provinces == new GeographyEntitySyncCounts(0, 0, 2, 0) &&
                         dryRunResult.Value.Report.Cities == new GeographyEntitySyncCounts(0, 0, 3, 0);
        (sawInitial || sawUpdated).Should().BeTrue();
    }

    private async Task<WebApplication> StartAppAsync(string strapiKey, string frontendKey)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = Environments.Development
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseDefaultServiceProvider(settings => settings.ValidateOnBuild = false);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["Strapi:JwtSecret"] = JwtSecret,
            ["Strapi:JwtIssuer"] = JwtIssuer,
            ["Strapi:JwtAudience"] = JwtAudience,
            ["Strapi:BaseUrl"] = "http://127.0.0.1:1",
            ["Strapi:ServiceKey"] = "dummy-strapi-service-key",
            [StrapiServiceKeyFilter.StrapiKeyName] = strapiKey,
            [StrapiServiceKeyFilter.FrontendKeyName] = frontendKey
        });

        builder.Services.AddPresentationServices(builder.Configuration);
        builder.Services.AddApplicationServices();
        builder.Services.AddControllers()
            .AddApplicationPart(typeof(AdminGeographyController).Assembly);
        builder.Services.AddInfrastructureServices(builder.Configuration);

        var hostedServices = builder.Services
            .Where(item => item.ServiceType == typeof(IHostedService) &&
                item.ImplementationType?.Namespace?.StartsWith("ByeMoney", StringComparison.Ordinal) == true)
            .ToList();
        foreach (var descriptor in hostedServices)
        {
            builder.Services.Remove(descriptor);
        }

        builder.Services.AddSingleton(_options);
        builder.Services.AddScoped<ApplicationDbContext>();

        var app = builder.Build();
        app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();

        await app.StartAsync();
        return app;
    }

    private static HttpClient CreateClient(WebApplication app)
    {
        var address = app.Urls.Single();
        return new HttpClient { BaseAddress = new Uri(address) };
    }

    private async Task<(string AdminExternalId, string PlainExternalId)> SeedUsersAsync()
    {
        await using var db = CreateDbContext();

        var role = Role.Create($"GeoReadAdmin-{Guid.NewGuid():N}");
        var adminUser = User.CreateInitial($"geo-admin-{Guid.NewGuid():N}");
        var plainUser = User.CreateInitial($"geo-plain-{Guid.NewGuid():N}");

        db.AddRange(role, adminUser, plainUser);
        await db.SaveChangesAsync();

        db.AddRange(
            RolePermission.Create(role.Id, PermissionConfiguration.CoursesManagePermissionId),
            UserRole.Create(adminUser.Id, role.Id));
        await db.SaveChangesAsync();

        return (adminUser.ExternalUserId, plainUser.ExternalUserId);
    }

    private static string CreateToken(string externalUserId)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var handler = new JsonWebTokenHandler();

        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = JwtIssuer,
            Audience = JwtAudience,
            Subject = new ClaimsIdentity([new Claim("id", "1"), new Claim("documentId", externalUserId)]),
            Expires = DateTime.UtcNow.AddMinutes(30),
            SigningCredentials = credentials
        });
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("errorCode", out var code) ? code.GetString() : null;
    }

    private sealed class StaticPostexLocalityClient(IReadOnlyList<PostexProvinceDto> provinces)
        : ByeMoney.Application.Modules.Geography.Interfaces.IPostexLocalityClient
    {
        public bool IsConfigured => true;

        public Task<PostexLocalityFetchResult> FetchAllLocalitiesAsync(CancellationToken ct) =>
            Task.FromResult(new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Succeeded,
                provinces,
                StatusCodes.Status200OK,
                []));
    }
}
