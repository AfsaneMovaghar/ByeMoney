using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ByeMoney.API;
using ByeMoney.API.Controllers;
using ByeMoney.API.Middleware;
using ByeMoney.Application;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Domain.Modules.Identity.Permissions;
using ByeMoney.Domain.Modules.Identity.Roles;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure;
using ByeMoney.Infrastructure.Modules.Identity.Persistence.Permission;
using ByeMoney.Infrastructure.Modules.Purchases.Persistence;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace ByeMoney.UnitTests;

/// <summary>
/// پذیرش HTTP و PostgreSQL برای API مدیریت و انتقال تنظیمات مستقل ارسال هر مبدأ (I18).
/// </summary>
public sealed class ShippingOriginSettingHttpPostgresTests : IAsyncLifetime
{
    private const string JwtSecret = "shipping-origin-settings-http-tests-secret-32b";
    private const string JwtIssuer = "bye-money-tests-issuer";
    private const string JwtAudience = "bye-money-tests-audience";

    private readonly string _schema = "shipping_origin_setting_http_" + Guid.NewGuid().ToString("N");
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
    public async Task AuthorizationGetPutIndependenceAndValidationHoldOverHttpWithRealJwt()
    {
        var seed = await SeedAsync();
        await using var app = await StartAppAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        // 401 without token
        (await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/ramsar/settings", null))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 403 without Courses.Manage permission
        (await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/ramsar/settings", Token(seed.PlainUser)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/ramsar/settings", Token(seed.PlainUser), ValidFixedPayload()))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins/settings/import", Token(seed.PlainUser), """{"source":{}}"""))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var adminToken = Token(seed.AdminUser);

        // Origin created via POST has no default setting
        var createOriginPayload = $$"""
            {
              "originId": "lahijan",
              "displayName": "لاهیجان",
              "regionId": "{{ShippingRegionConfiguration.NorthRegionId.Value}}"
            }
            """;
        var createRes = await SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins", adminToken, createOriginPayload);
        createRes.StatusCode.Should().Be(HttpStatusCode.Created);

        // Non-existent origin -> 404 ORIGIN_NOT_FOUND
        var missingOriginGet = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/does-not-exist/settings", adminToken);
        missingOriginGet.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await AssertErrorCodeAsync(missingOriginGet, ShippingOriginErrorCodes.OriginNotFound);

        var missingOriginPut = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/does-not-exist/settings", adminToken, ValidFixedPayload());
        missingOriginPut.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await AssertErrorCodeAsync(missingOriginPut, ShippingOriginErrorCodes.OriginNotFound);

        // Existing origin without settings -> 404 ORIGIN_SETTING_NOT_FOUND
        var unsetGet = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/lahijan/settings", adminToken);
        unsetGet.StatusCode.Should().Be(HttpStatusCode.NotFound);
        await AssertErrorCodeAsync(unsetGet, ShippingOriginErrorCodes.OriginSettingNotFound);

        // Omitted packagingAmountInNoor must return 400 (never silently become 0)
        var omittedPackagingPayload = """
            {
              "costMode": "Fixed",
              "fixedAmountInNoor": 150000,
              "freeShippingThresholdInNoor": null,
              "packagingMode": "Manual",
              "collectionType": "courier_drop_off",
              "courierCode": "IR_POST",
              "serviceType": "EXPRESS"
            }
            """;
        var omittedRes = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/ramsar/settings", adminToken, omittedPackagingPayload);
        omittedRes.StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // PUT creates independent setting for ramsar (north) with null threshold and Fixed + Postex packaging
        var ramsarPut = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/ramsar/settings", adminToken, """
            {
              "costMode": "Fixed",
              "fixedAmountInNoor": 150000,
              "freeShippingThresholdInNoor": null,
              "packagingMode": "Postex",
              "packagingAmountInNoor": 15000,
              "collectionType": "courier_drop_off",
              "courierCode": "ir_post",
              "serviceType": "express"
            }
            """);
        ramsarPut.StatusCode.Should().Be(HttpStatusCode.OK);
        var ramsarJson = await ramsarPut.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(ramsarJson))
        {
            var root = doc.RootElement;
            root.GetProperty("originId").GetString().Should().Be("ramsar");
            root.GetProperty("costMode").GetString().Should().Be("Fixed");
            root.GetProperty("fixedAmountInNoor").GetDecimal().Should().Be(150_000m);
            root.GetProperty("freeShippingThresholdInNoor").ValueKind.Should().Be(JsonValueKind.Null);
            root.GetProperty("packagingMode").GetString().Should().Be("Postex");
            root.GetProperty("packagingAmountInNoor").GetDecimal().Should().Be(15_000m);
            root.GetProperty("collectionType").GetString().Should().Be("courier_drop_off");
            root.GetProperty("courierCode").GetString().Should().Be("IR_POST");
            root.GetProperty("serviceType").GetString().Should().Be("EXPRESS");
            root.GetProperty("updatedAtUtc").ValueKind.Should().Be(JsonValueKind.Null);
            ramsarJson.Should().NotContainEquivalentOf("rialPerNoor");
            ramsarJson.Should().NotContainEquivalentOf("apiKey");
        }

        // PUT creates completely independent setting for rasht (ALSO in north region) with zero threshold
        var rashtPut = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/rasht/settings", adminToken, """
            {
              "costMode": "Postex",
              "fixedAmountInNoor": null,
              "freeShippingThresholdInNoor": 0,
              "packagingMode": "Manual",
              "packagingAmountInNoor": 25000,
              "collectionType": "postex_drop_off",
              "courierCode": "CHAPAR",
              "serviceType": "CHAPAR"
            }
            """);
        rashtPut.StatusCode.Should().Be(HttpStatusCode.OK);

        // Update ramsar to Postex while keeping fixedAmountInNoor preserved -> rasht stays untouched
        var ramsarUpdate = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/ramsar/settings", adminToken, """
            {
              "costMode": "Postex",
              "fixedAmountInNoor": 150000,
              "freeShippingThresholdInNoor": 500000,
              "packagingMode": "Manual",
              "packagingAmountInNoor": 15000,
              "collectionType": "pick_up",
              "courierCode": "IR_POST",
              "serviceType": "PRIORITY"
            }
            """);
        ramsarUpdate.StatusCode.Should().Be(HttpStatusCode.OK);

        // Verify ramsar and rasht are independently stored
        var ramsarGet = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/ramsar/settings", adminToken);
        ramsarGet.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await ramsarGet.Content.ReadAsStringAsync()))
        {
            var r = doc.RootElement;
            r.GetProperty("costMode").GetString().Should().Be("Postex");
            r.GetProperty("fixedAmountInNoor").GetDecimal().Should().Be(150_000m);
            r.GetProperty("freeShippingThresholdInNoor").GetDecimal().Should().Be(500_000m);
            r.GetProperty("collectionType").GetString().Should().Be("pick_up");
            r.GetProperty("serviceType").GetString().Should().Be("PRIORITY");
            r.GetProperty("updatedAtUtc").ValueKind.Should().Be(JsonValueKind.String);
        }

        var rashtGet = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/rasht/settings", adminToken);
        rashtGet.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await rashtGet.Content.ReadAsStringAsync()))
        {
            var r = doc.RootElement;
            r.GetProperty("costMode").GetString().Should().Be("Postex");
            r.GetProperty("fixedAmountInNoor").ValueKind.Should().Be(JsonValueKind.Null);
            r.GetProperty("freeShippingThresholdInNoor").GetDecimal().Should().Be(0m);
            r.GetProperty("packagingMode").GetString().Should().Be("Manual");
            r.GetProperty("packagingAmountInNoor").GetDecimal().Should().Be(25_000m);
            r.GetProperty("collectionType").GetString().Should().Be("postex_drop_off");
            r.GetProperty("courierCode").GetString().Should().Be("CHAPAR");
            r.GetProperty("serviceType").GetString().Should().Be("CHAPAR");
        }
    }

    [CartPostgresFact]
    public async Task AdminOriginResponsesExposeHasSettingsIndependentlyOfIsActiveWithoutPublicLeak()
    {
        var seed = await SeedAsync();
        await using var app = await StartAppAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var adminToken = Token(seed.AdminUser);

        // Initially neither active ramsar nor inactive rasht has settings.
        var initialList = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins", adminToken);
        initialList.StatusCode.Should().Be(HttpStatusCode.OK);
        var initialListJson = await initialList.Content.ReadAsStringAsync();
        initialListJson.Should().NotContainEquivalentOf("costMode");
        initialListJson.Should().NotContainEquivalentOf("fixedAmountInNoor");
        using (var doc = JsonDocument.Parse(initialListJson))
        {
            var items = doc.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("originId").GetString()!);
            items["ramsar"].GetProperty("isActive").GetBoolean().Should().BeTrue();
            items["ramsar"].GetProperty("hasSettings").GetBoolean().Should().BeFalse();
            items["rasht"].GetProperty("isActive").GetBoolean().Should().BeFalse();
            items["rasht"].GetProperty("hasSettings").GetBoolean().Should().BeFalse();
        }

        // Configure settings only for INACTIVE rasht.
        var rashtPut = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/rasht/settings", adminToken, ValidFixedPayload());
        rashtPut.StatusCode.Should().Be(HttpStatusCode.OK);

        // Admin list reflects hasSettings independent of isActive.
        var updatedList = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins", adminToken);
        updatedList.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await updatedList.Content.ReadAsStringAsync()))
        {
            var items = doc.RootElement.EnumerateArray().ToDictionary(e => e.GetProperty("originId").GetString()!);
            items["ramsar"].GetProperty("isActive").GetBoolean().Should().BeTrue();
            items["ramsar"].GetProperty("hasSettings").GetBoolean().Should().BeFalse();
            items["rasht"].GetProperty("isActive").GetBoolean().Should().BeFalse();
            items["rasht"].GetProperty("hasSettings").GetBoolean().Should().BeTrue();
        }

        // Admin detail matches.
        var ramsarDetail = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/ramsar", adminToken);
        ramsarDetail.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await ramsarDetail.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("hasSettings").GetBoolean().Should().BeFalse();
            doc.RootElement.TryGetProperty("costMode", out _).Should().BeFalse();
        }

        var rashtDetail = await SendAsync(client, HttpMethod.Get, "/api/admin/shipping-origins/rasht", adminToken);
        rashtDetail.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await rashtDetail.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("hasSettings").GetBoolean().Should().BeTrue();
            doc.RootElement.TryGetProperty("costMode", out _).Should().BeFalse();
        }

        // Public catalog endpoint MUST NOT expose hasSettings or any settings fields.
        var publicList = await SendAsync(client, HttpMethod.Get, "/api/shipping-origins", token: null);
        publicList.StatusCode.Should().Be(HttpStatusCode.OK);
        var publicJson = await publicList.Content.ReadAsStringAsync();
        publicJson.Should().NotContainEquivalentOf("hasSettings");
        publicJson.Should().NotContainEquivalentOf("costMode");
        publicJson.Should().NotContainEquivalentOf("packagingMode");
        publicJson.Should().NotContainEquivalentOf("collectionType");
        publicJson.Should().NotContainEquivalentOf("courierCode");
        publicJson.Should().NotContainEquivalentOf("serviceType");
    }

    [CartPostgresFact]
    public async Task ImportSupportsDefaultDryRunStrictValidationIdempotencyAndSellerIsolation()
    {
        var seed = await SeedAsync();
        await using var app = await StartAppAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var adminToken = Token(seed.AdminUser);

        // Pre-populate an admin-edited setting for ramsar; import must never overwrite it.
        var presetRes = await SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/ramsar/settings", adminToken, """
            {
              "costMode": "Fixed",
              "fixedAmountInNoor": 999000,
              "freeShippingThresholdInNoor": 1000000,
              "packagingMode": "Manual",
              "packagingAmountInNoor": 50000,
              "collectionType": "pick_up",
              "courierCode": "CHAPAR",
              "serviceType": "CHAPAR"
            }
            """);
        presetRes.StatusCode.Should().Be(HttpStatusCode.OK);

        // Invalid source with dryRun=false saves NOTHING.
        var invalidRes = await SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins/settings/import", adminToken, """
            {
              "dryRun": false,
              "source": {
                "costMode": "پستکس (استعلام آنلاین)",
                "fixedAmountInNoor": "170000",
                "freeShippingThresholdInNoor": null,
                "packagingMode": "",
                "packagingAmountInNoor": "",
                "collectionType": "تحویل توسط خودمان",
                "courierCode": "شرکت ملی پست",
                "serviceType": "پست پیشتاز"
              }
            }
            """);
        invalidRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await invalidRes.Content.ReadAsStringAsync()))
        {
            var root = doc.RootElement;
            root.GetProperty("sourceIsValid").GetBoolean().Should().BeFalse();
            root.GetProperty("resolvedSource").ValueKind.Should().Be(JsonValueKind.Null);
            root.GetProperty("createdCount").GetInt32().Should().Be(0);
            root.GetProperty("sourceIssues").EnumerateArray()
                .Select(i => i.GetProperty("code").GetString())
                .Should().BeEquivalentTo([
                    ShippingOriginSettingImportIssueCodes.MissingPackagingMode,
                    ShippingOriginSettingImportIssueCodes.MissingPackagingAmount
                ]);
        }

        await using (var db = CreateDbContext())
        {
            (await db.Set<ShippingOriginSetting>().CountAsync()).Should().Be(1);
        }

        // Valid Strapi Persian snapshot with dryRun OMITTED -> defaults to dryRun=true and writes nothing.
        var defaultDryRunPayload = """
            {
              "source": {
                "costMode": "پستکس (استعلام آنلاین)",
                "fixedAmountInNoor": "170000",
                "freeShippingThresholdInNoor": null,
                "packagingMode": "دستی",
                "packagingAmountInNoor": "10000",
                "collectionType": "تحویل توسط خودمان",
                "courierCode": "شرکت ملی پست",
                "serviceType": "پست پیشتاز"
              }
            }
            """;
        var dryRunRes = await SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins/settings/import", adminToken, defaultDryRunPayload);
        dryRunRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await dryRunRes.Content.ReadAsStringAsync()))
        {
            var root = doc.RootElement;
            root.GetProperty("dryRun").GetBoolean().Should().BeTrue();
            root.GetProperty("sourceIsValid").GetBoolean().Should().BeTrue();
            root.GetProperty("totalTargetOrigins").GetInt32().Should().Be(2); // ramsar + rasht (NOT buy-money origin)
            root.GetProperty("createdCount").GetInt32().Should().Be(1);
            root.GetProperty("skippedExistingCount").GetInt32().Should().Be(1);
            root.GetProperty("resolvedSource").GetProperty("courierCode").GetString().Should().Be("IR_POST");
            root.GetProperty("resolvedSource").GetProperty("serviceType").GetString().Should().Be("EXPRESS");
            root.GetProperty("items").EnumerateArray()
                .Single(i => i.GetProperty("originId").GetString() == "rasht")
                .GetProperty("action").GetString().Should().Be(ShippingOriginSettingImportActions.WouldCreate);
        }

        await using (var db = CreateDbContext())
        {
            (await db.Set<ShippingOriginSetting>().CountAsync()).Should().Be(1);
        }

        // Apply import (dryRun=false) with explicit originIds including missing, duplicate, and other-seller origins.
        var applyPayload = """
            {
              "dryRun": false,
              "originIds": ["ramsar", "rasht", "other-seller-origin", "missing-origin", "dup-origin", "dup-origin"],
              "source": {
                "costMode": "پستکس (استعلام آنلاین)",
                "fixedAmountInNoor": "170000",
                "freeShippingThresholdInNoor": null,
                "packagingMode": "دستی",
                "packagingAmountInNoor": "10000",
                "collectionType": "تحویل توسط خودمان",
                "courierCode": "شرکت ملی پست",
                "serviceType": "پست پیشتاز"
              }
            }
            """;
        var applyRes = await SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins/settings/import", adminToken, applyPayload);
        applyRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await applyRes.Content.ReadAsStringAsync()))
        {
            var root = doc.RootElement;
            root.GetProperty("dryRun").GetBoolean().Should().BeFalse();
            root.GetProperty("createdCount").GetInt32().Should().Be(1);
            root.GetProperty("skippedExistingCount").GetInt32().Should().Be(1);
            root.GetProperty("skippedInvalidCount").GetInt32().Should().Be(4);
            var items = root.GetProperty("items").EnumerateArray().ToList();
            items.Single(i => i.GetProperty("originId").GetString() == "other-seller-origin")
                .GetProperty("issues")[0].GetProperty("code").GetString()
                .Should().Be(ShippingOriginSettingImportIssueCodes.ExistingOriginOtherSeller);
            items.Single(i => i.GetProperty("originId").GetString() == "missing-origin")
                .GetProperty("issues")[0].GetProperty("code").GetString()
                .Should().Be(ShippingOriginSettingImportIssueCodes.OriginNotFound);
        }

        // Rerun is 100% idempotent and preserves both existing and imported settings and origin IsActive flags.
        var rerunRes = await SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins/settings/import", adminToken, """
            {
              "dryRun": false,
              "source": {
                "costMode": "نرخ ثابت",
                "fixedAmountInNoor": "111",
                "freeShippingThresholdInNoor": "222",
                "packagingMode": "پستکس",
                "packagingAmountInNoor": "333",
                "collectionType": "جمع‌آوری توسط پیک",
                "courierCode": "دکاپست",
                "serviceType": "دکاپیشرو بین شهری"
              }
            }
            """);
        rerunRes.StatusCode.Should().Be(HttpStatusCode.OK);
        using (var doc = JsonDocument.Parse(await rerunRes.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("createdCount").GetInt32().Should().Be(0);
            doc.RootElement.GetProperty("skippedExistingCount").GetInt32().Should().Be(2);
        }

        await using (var db = CreateDbContext())
        {
            var ramsarSetting = await db.Set<ShippingOriginSetting>().AsNoTracking().SingleAsync(s => s.Id == seed.RamsarId);
            ramsarSetting.FixedAmountInNoor.Should().Be(999_000m);
            ramsarSetting.CourierCode.Should().Be("CHAPAR");

            var rashtSetting = await db.Set<ShippingOriginSetting>().AsNoTracking().SingleAsync(s => s.Id == seed.RashtId);
            rashtSetting.CostMode.Should().Be(ShippingCostMode.Postex);
            rashtSetting.FixedAmountInNoor.Should().Be(170_000m);
            rashtSetting.FreeShippingThresholdInNoor.Should().BeNull();
            rashtSetting.PackagingMode.Should().Be(ShippingPackagingMode.Manual);
            rashtSetting.PackagingAmountInNoor.Should().Be(10_000m);
            rashtSetting.CollectionType.Should().Be(ShippingCollectionType.CourierDropOff);
            rashtSetting.CourierCode.Should().Be("IR_POST");
            rashtSetting.ServiceType.Should().Be("EXPRESS");

            var rashtOrigin = await db.Set<ShippingOrigin>().AsNoTracking().SingleAsync(o => o.Id == seed.RashtId);
            rashtOrigin.IsActive.Should().BeFalse();

            var otherSetting = await db.Set<ShippingOriginSetting>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == seed.OtherSellerOriginId);
            otherSetting.Should().BeNull();
        }
    }

    [CartPostgresFact]
    public async Task ConcurrentPutAndImportCreateSingleSettingWithoutServerError()
    {
        var seed = await SeedAsync();
        await using var app = await StartAppAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var adminToken = Token(seed.AdminUser);

        var putTask = SendJsonAsync(client, HttpMethod.Put, "/api/admin/shipping-origins/rasht/settings", adminToken, """
            {
              "costMode": "Fixed",
              "fixedAmountInNoor": 220000,
              "freeShippingThresholdInNoor": 600000,
              "packagingMode": "Manual",
              "packagingAmountInNoor": 15000,
              "collectionType": "pick_up",
              "courierCode": "IR_POST",
              "serviceType": "EXPRESS"
            }
            """);

        var importTask = SendJsonAsync(client, HttpMethod.Post, "/api/admin/shipping-origins/settings/import", adminToken, """
            {
              "dryRun": false,
              "originIds": ["rasht"],
              "source": {
                "costMode": "پستکس (استعلام آنلاین)",
                "fixedAmountInNoor": "170000",
                "freeShippingThresholdInNoor": null,
                "packagingMode": "دستی",
                "packagingAmountInNoor": "0",
                "collectionType": "تحویل توسط خودمان",
                "courierCode": "شرکت ملی پست",
                "serviceType": "پست پیشتاز"
              }
            }
            """);

        var responses = await Task.WhenAll(putTask, importTask);
        responses.Select(r => r.StatusCode).Should().OnlyContain(
            code => code == HttpStatusCode.OK || code == HttpStatusCode.Conflict);

        foreach (var response in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
        {
            await AssertErrorCodeAsync(response, ShippingOriginErrorCodes.ConcurrentChange);
        }

        await using var db = CreateDbContext();
        (await db.Set<ShippingOriginSetting>().CountAsync(s => s.Id == seed.RashtId)).Should().Be(1);
    }

    private async Task<SeedData> SeedAsync()
    {
        await using var db = CreateDbContext();

        var role = Role.Create("CoursesManagerTest");
        var admin = User.CreateInitial("ext-admin-" + Guid.NewGuid().ToString("N")[..8]);
        var plain = User.CreateInitial("ext-plain-" + Guid.NewGuid().ToString("N")[..8]);

        var north = await db.Set<ShippingRegion>().SingleAsync(r => r.Id == ShippingRegionConfiguration.NorthRegionId);
        var otherRegion = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.BuyMoney, "buymoney-north", "شمال بای‌مانی");

        var ramsar = ShippingOrigin.Create(
            ShippingOriginId.New(),
            "ramsar",
            FinancialScope.TarheElahi,
            "رامسر",
            north,
            CreateValidSender(),
            isActive: true);
        var rasht = ShippingOrigin.Create(
            ShippingOriginId.New(),
            "rasht",
            FinancialScope.TarheElahi,
            "رشت",
            north);
        var otherSellerOrigin = ShippingOrigin.Create(
            ShippingOriginId.New(),
            "other-seller-origin",
            FinancialScope.BuyMoney,
            "مبدأ فروشنده دیگر",
            otherRegion);

        db.AddRange(role, admin, plain, otherRegion, ramsar, rasht, otherSellerOrigin);
        await db.SaveChangesAsync();

        db.AddRange(
            RolePermission.Create(role.Id, PermissionConfiguration.CoursesManagePermissionId),
            UserRole.Create(admin.Id, role.Id));
        await db.SaveChangesAsync();

        return new SeedData(admin, plain, ramsar.Id, rasht.Id, otherSellerOrigin.Id);
    }

    private async Task<WebApplication> StartAppAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            EnvironmentName = "Testing"
        });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseDefaultServiceProvider(settings => settings.ValidateOnBuild = false);
        builder.Logging.ClearProviders();

        var settings = new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = _connectionString,
            ["Strapi:JwtSecret"] = JwtSecret,
            ["Strapi:JwtIssuer"] = JwtIssuer,
            ["Strapi:JwtAudience"] = JwtAudience
        };
        builder.Configuration.AddInMemoryCollection(settings);

        builder.Services.AddPresentationServices(builder.Configuration);
        builder.Services.AddApplicationServices();
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminShippingOriginsController).Assembly);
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

    private static string Token(User user)
    {
        var handler = new JsonWebTokenHandler();
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(JwtSecret));
        return handler.CreateToken(new SecurityTokenDescriptor
        {
            Issuer = JwtIssuer,
            Audience = JwtAudience,
            Expires = DateTime.UtcNow.AddMinutes(15),
            Subject = new ClaimsIdentity([new Claim("id", "1"), new Claim("documentId", user.ExternalUserId)]),
            SigningCredentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256)
        });
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string? token)
    {
        using var request = new HttpRequestMessage(method, url);
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string url,
        string? token,
        string json)
    {
        using var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        if (!string.IsNullOrEmpty(token))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task AssertErrorCodeAsync(HttpResponseMessage response, string expectedCode)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("errorCode").GetString().Should().Be(expectedCode);
    }

    private static string ValidFixedPayload() => """
        {
          "costMode": "Fixed",
          "fixedAmountInNoor": 150000,
          "freeShippingThresholdInNoor": 500000,
          "packagingMode": "Manual",
          "packagingAmountInNoor": 10000,
          "collectionType": "courier_drop_off",
          "courierCode": "IR_POST",
          "serviceType": "EXPRESS"
        }
        """;

    private static ShippingSenderProfile CreateValidSender() =>
        ShippingSenderProfile.Create(
            firstName: "علی",
            lastName: "رضایی",
            mobileNo: "09111234567",
            telephoneNo: "01155223344",
            address: "رامسر، خیابان شهید مطهری، پلاک ۱۰",
            cityId: 573,
            cityName: "رامسر",
            companyName: "خاک تا افلاک",
            nationalCode: "0012345678",
            postCode: "4691712345",
            lat: 36.9169,
            lon: 50.6584);

    private sealed record SeedData(
        User AdminUser,
        User PlainUser,
        ShippingOriginId RamsarId,
        ShippingOriginId RashtId,
        ShippingOriginId OtherSellerOriginId);
}
