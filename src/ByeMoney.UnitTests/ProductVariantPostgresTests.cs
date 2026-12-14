using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using ByeMoney.API;
using ByeMoney.API.Controllers;
using ByeMoney.API.Middleware;
using ByeMoney.Application;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Interfaces;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Domain.Modules.Identity.Permissions;
using ByeMoney.Domain.Modules.Identity.Roles;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Infrastructure;
using ByeMoney.Infrastructure.Modules.Identity.Persistence.Role;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed class ProductVariantPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "product_variant_pg_" + Guid.NewGuid().ToString("N");
    private readonly User _buyer = User.CreateFromStrapi(
        "variant-buyer-" + Guid.NewGuid().ToString("N"),
        firstName: "Sara",
        lastName: "Ahmadi",
        confirmed: true);
    private readonly User _admin = User.CreateFromStrapi(
        "variant-admin-" + Guid.NewGuid().ToString("N"),
        confirmed: true);
    private readonly User _financeAdmin = User.CreateFromStrapi(
        "variant-finance-" + Guid.NewGuid().ToString("N"),
        confirmed: true);

    private string _connectionString = null!;
    private DbContextOptions<ApplicationDbContext> _dbOptions = null!;
    private ServiceProvider _provider = null!;

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("BYEMONEY_CART_PG_TESTS") != "1")
        {
            return;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "ByeMoney.sln")))
        {
            directory = directory.Parent;
        }

        var configuration = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(directory!.FullName, "src", "ByeMoney.API"))
            .AddJsonFile("appsettings.json")
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        _connectionString = configuration.GetConnectionString("DefaultConnection")!;
        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(_connectionString) { SearchPath = _schema, Pooling = false };
        var testConfig = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(directory.FullName, "src", "ByeMoney.API"))
            .AddJsonFile("appsettings.json")
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = builder.ConnectionString,
            })
            .Build();

        _dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(builder.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema))
            .Options;

        _provider = new ServiceCollection()
            .AddSingleton(_dbOptions)
            .AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(builder.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema)))
            .AddApplicationServices()
            .AddInfrastructureServices(testConfig)
            .AddSingleton(Mock.Of<ICartPricingClient>())
            .BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();

        db.AddRange(_buyer, _admin, _financeAdmin);
        db.Add(UserRole.Create(_admin.Id, RoleConfiguration.AdminRoleId));
        db.Add(UserRole.Create(_financeAdmin.Id, RoleConfiguration.FinanceAdminRoleId));
        await db.SaveChangesAsync();

        var credit = scope.ServiceProvider.GetRequiredService<INoorCreditService>();
        await credit.CreditAsync(new NoorCreditRequest(
            FinancialScope.TarheElahi, _buyer.Id, 2000m, LedgerBalanceType.Regular,
            LedgerReferenceType.AdminGrant, "variant-pg-reg"), default);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        if (!string.IsNullOrWhiteSpace(_connectionString))
        {
            await using var connection = new NpgsqlConnection(_connectionString);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    [CartPostgresFact]
    public async Task CheckoutPersistsExternalParentId_AndHistoryOrdersReceiptsAndReportsReadWithoutCartItems()
    {
        const string parentCheeseId = "prod-parent-cheese";
        const string variant1Id = "var-cheese-1kg";
        const string variant2Id = "var-cheese-2kg";
        const string standaloneId = "prod-standalone-butter";

        var cartId = Guid.NewGuid();
        var address = new ShippingAddress("v1", "تهران", "تهران", "1234567890", "خیابان ولیعصر پلاک ۱۰", "سارا احمدی", "09120000000", "city-1");
        var pricingMock = new Mock<ICartPricingClient>();
        pricingMock
            .Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(new CartQuote(
                req.CartId,
                req.BuyerExternalUserId,
                req.CouponCode,
                [
                    new(variant1Id, "پنیر محلی - ۱ کیلویی", 100m, 0m, 0m, 100m, ProductItemType.Product, parentCheeseId, 1, new ParcelFacts(1000, 15, 10, 10, 1000000, false, 4), 450000m, "IRR"),
                    new(variant2Id, "پنیر محلی - ۲ کیلویی", 180m, 0m, 0m, 360m, ProductItemType.Product, parentCheeseId, 2, new ParcelFacts(2000, 20, 15, 15, 3600000, false, 5), 800000m, "IRR"),
                    new(standaloneId, "کره محلی", 60m, 0m, 0m, 60m, ProductItemType.Product, null, 1, new ParcelFacts(500, 10, 10, 10, 600000, false, 4), 250000m, "IRR")
                ],
                520m, 0m, 0m, 20m, "ارسال ثابت", 540m, address, "ramsar", "رامسر", null,
                PackagingAmountInNoor: 5m,
                EstimatedCarrierCostIrr: 150000m)));
        pricingMock
            .Setup(x => x.TransitionAsync(It.IsAny<CartTransitionRequest>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Result.Success());

        using var scope = _provider.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<ICartStore>();
        var users = scope.ServiceProvider.GetRequiredService<IUserRepository>();
        var wallets = scope.ServiceProvider.GetRequiredService<IWalletRepository>();
        var settings = scope.ServiceProvider.GetRequiredService<ISystemSettingRepository>();
        var purchases = scope.ServiceProvider.GetRequiredService<ICoursePurchaseRepository>();
        var topUps = scope.ServiceProvider.GetRequiredService<ITopUpRequestRepository>();
        var cartService = new CartService(store, pricingMock.Object, users, wallets, settings, purchases, topUps);

        var inputs = new[]
        {
            new CartItemInput(variant1Id, ProductItemType.Product, 1),
            new CartItemInput(variant2Id, ProductItemType.Product, 2),
            new CartItemInput(standaloneId, ProductItemType.Product, 1)
        };

        var prep = await cartService.PrepareAsync(_buyer.Id.Value, cartId, inputs, null, default);
        prep.IsSuccess.Should().BeTrue(prep.ErrorMessage ?? prep.ErrorCode);

        var pay = await cartService.PurchaseAsync(_buyer.Id.Value, cartId, default);
        pay.IsSuccess.Should().BeTrue(pay.ErrorMessage ?? pay.ErrorCode);

        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var stored = await db.Set<PhysicalProductPurchase>().AsNoTracking()
            .Where(x => x.CartId == cartId)
            .ToListAsync();
        stored.Should().HaveCount(3);
        var pVar1 = stored.Single(x => x.ExternalProductId == variant1Id);
        var pVar2 = stored.Single(x => x.ExternalProductId == variant2Id);
        var pStandalone = stored.Single(x => x.ExternalProductId == standaloneId);
        pVar1.ExternalParentId.Should().Be(parentCheeseId);
        pVar2.ExternalParentId.Should().Be(parentCheeseId);
        pStandalone.ExternalParentId.Should().BeNull();

        // Erase CartItems.ParentExternalId in Postgres to verify readers & reports do NOT join CartItems for ExternalParentId.
        await db.Database.ExecuteSqlRawAsync(
            "UPDATE \"CartItems\" SET \"ParentExternalId\" = NULL WHERE \"CartId\" = {0}", cartId);

        await using var app = await BuildTestAppAsync();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var jsonOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);

        // 1. GET /api/purchases & GET /api/purchases/{purchaseId}
        var myPurchasesRes = await SendAsync(client, "/api/purchases?page=1&pageSize=20", _buyer);
        myPurchasesRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var myPage = JsonSerializer.Deserialize<PurchasePage<PurchaseListItem>>(
            await myPurchasesRes.Content.ReadAsStringAsync(), jsonOptions)!;
        myPage.Items.Single(x => x.ExternalItemId == variant1Id).ParentExternalId.Should().Be(parentCheeseId);
        myPage.Items.Single(x => x.ExternalItemId == variant2Id).ParentExternalId.Should().Be(parentCheeseId);
        myPage.Items.Single(x => x.ExternalItemId == standaloneId).ParentExternalId.Should().BeNull();

        var var1ReceiptRes = await SendAsync(client, $"/api/purchases/{pVar1.Id.Value}", _buyer);
        var1ReceiptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var var1Receipt = JsonSerializer.Deserialize<PurchaseReceipt>(
            await var1ReceiptRes.Content.ReadAsStringAsync(), jsonOptions)!;
        var1Receipt.ParentExternalId.Should().Be(parentCheeseId);

        var standaloneReceiptRes = await SendAsync(client, $"/api/purchases/{pStandalone.Id.Value}", _buyer);
        standaloneReceiptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var standaloneReceipt = JsonSerializer.Deserialize<PurchaseReceipt>(
            await standaloneReceiptRes.Content.ReadAsStringAsync(), jsonOptions)!;
        standaloneReceipt.ParentExternalId.Should().BeNull();

        // 2. GET /api/admin/purchases & GET /api/admin/purchases/{purchaseId}
        var adminPurchasesRes = await SendAsync(client, "/api/admin/purchases?page=1&pageSize=20", _admin);
        adminPurchasesRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var adminPage = JsonSerializer.Deserialize<PurchasePage<AdminPurchaseListItem>>(
            await adminPurchasesRes.Content.ReadAsStringAsync(), jsonOptions)!;
        adminPage.Items.Single(x => x.PurchaseId == pVar1.Id.Value).ParentExternalId.Should().Be(parentCheeseId);
        adminPage.Items.Single(x => x.PurchaseId == pVar2.Id.Value).ParentExternalId.Should().Be(parentCheeseId);
        adminPage.Items.Single(x => x.PurchaseId == pStandalone.Id.Value).ParentExternalId.Should().BeNull();

        var adminVarReceiptRes = await SendAsync(client, $"/api/admin/purchases/{pVar2.Id.Value}", _admin);
        adminVarReceiptRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var adminVarReceipt = JsonSerializer.Deserialize<PurchaseReceipt>(
            await adminVarReceiptRes.Content.ReadAsStringAsync(), jsonOptions)!;
        adminVarReceipt.ParentExternalId.Should().Be(parentCheeseId);

        // 3. Orders & order receipts (buyer + admin)
        var orderId = $"cart:{cartId:D}";
        foreach (var (url, actor, isAdmin) in new[]
        {
            ($"/api/me/orders/{orderId}", _buyer, false),
            ($"/api/admin/orders/{orderId}", _admin, true)
        })
        {
            var res = await SendAsync(client, url, actor);
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            using var orderDoc = JsonDocument.Parse(await res.Content.ReadAsStringAsync());
            var itemsElement = isAdmin
                ? orderDoc.RootElement.GetProperty("order").GetProperty("items")
                : orderDoc.RootElement.GetProperty("items");
            var itemsList = itemsElement.EnumerateArray().ToArray();
            itemsList.Single(x => x.GetProperty("externalItemId").GetString() == variant1Id)
                .GetProperty("parentExternalId").GetString().Should().Be(parentCheeseId);
            itemsList.Single(x => x.GetProperty("externalItemId").GetString() == variant2Id)
                .GetProperty("parentExternalId").GetString().Should().Be(parentCheeseId);
            itemsList.Single(x => x.GetProperty("externalItemId").GetString() == standaloneId)
                .GetProperty("parentExternalId").ValueKind.Should().Be(JsonValueKind.Null);
        }

        foreach (var (url, actor) in new[]
        {
            ($"/api/me/orders/{orderId}/receipt", _buyer),
            ($"/api/admin/orders/{orderId}/receipt", _admin)
        })
        {
            var res = await SendAsync(client, url, actor);
            res.StatusCode.Should().Be(HttpStatusCode.OK);
            var orderReceipt = JsonSerializer.Deserialize<OrderReceipt>(await res.Content.ReadAsStringAsync(), jsonOptions)!;
            orderReceipt.Items.Single(x => x.ExternalItemId == variant1Id).ParentExternalId.Should().Be(parentCheeseId);
            orderReceipt.Items.Single(x => x.ExternalItemId == variant2Id).ParentExternalId.Should().Be(parentCheeseId);
            orderReceipt.Items.Single(x => x.ExternalItemId == standaloneId).ParentExternalId.Should().BeNull();
        }

        // 4. Sales reports: filter by parent product ID without needing CartItems
        var byParentRes = await SendAsync(
            client,
            $"/api/admin/reports/product-sales-lines?externalProductId={Uri.EscapeDataString(parentCheeseId)}&page=1&pageSize=20",
            _financeAdmin);
        byParentRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var byParentPage = JsonSerializer.Deserialize<PurchasePage<ProductSalesLineReportItem>>(
            await byParentRes.Content.ReadAsStringAsync(), jsonOptions)!;
        byParentPage.TotalCount.Should().Be(2);
        byParentPage.Items.Select(x => x.ExternalProductId).Should().BeEquivalentTo([variant1Id, variant2Id]);
        byParentPage.Items.Should().OnlyContain(x => x.ExternalParentId == parentCheeseId);

        var byVariantRes = await SendAsync(
            client,
            $"/api/admin/reports/product-sales-lines?externalProductId={Uri.EscapeDataString(variant1Id)}&page=1&pageSize=20",
            _financeAdmin);
        byVariantRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var byVariantPage = JsonSerializer.Deserialize<PurchasePage<ProductSalesLineReportItem>>(
            await byVariantRes.Content.ReadAsStringAsync(), jsonOptions)!;
        byVariantPage.Items.Should().ContainSingle().Which.ExternalParentId.Should().Be(parentCheeseId);

        var byStandaloneRes = await SendAsync(
            client,
            $"/api/admin/reports/product-sales-lines?externalProductId={Uri.EscapeDataString(standaloneId)}&page=1&pageSize=20",
            _financeAdmin);
        byStandaloneRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var byStandalonePage = JsonSerializer.Deserialize<PurchasePage<ProductSalesLineReportItem>>(
            await byStandaloneRes.Content.ReadAsStringAsync(), jsonOptions)!;
        byStandalonePage.Items.Should().ContainSingle().Which.ExternalParentId.Should().BeNull();

        var summaryFrom = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-1).ToString("O"));
        var summaryTo = Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("O"));
        var summaryRes = await SendAsync(
            client,
            $"/api/admin/reports/sales-profit-summary?fromUtc={summaryFrom}&toUtc={summaryTo}",
            _financeAdmin);
        summaryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var summary = JsonSerializer.Deserialize<SalesProfitSummaryReport>(
            await summaryRes.Content.ReadAsStringAsync(), jsonOptions)!;
        summary.Products.Single(x => x.ExternalProductId == variant1Id).ExternalParentId.Should().Be(parentCheeseId);
        summary.Products.Single(x => x.ExternalProductId == variant2Id).ExternalParentId.Should().Be(parentCheeseId);
        summary.Products.Single(x => x.ExternalProductId == standaloneId).ExternalParentId.Should().BeNull();
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string url, User user)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.Add("X-Test-UserId", user.Id.Value.ToString());
        req.Headers.Add("X-Test-ExternalUserId", user.ExternalUserId);
        return client.SendAsync(req);
    }

    private async Task<WebApplication> BuildTestAppAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseDefaultServiceProvider(settings => settings.ValidateOnBuild = false);
        builder.Logging.ClearProviders();

        var connStr = new NpgsqlConnectionStringBuilder(_connectionString) { SearchPath = _schema, Pooling = false }.ConnectionString;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connStr,
            ["Strapi:JwtSecret"] = "product-variant-tests-secret-at-least-32-bytes",
            ["Strapi:JwtIssuer"] = "product-variant-tests-issuer",
            ["Strapi:JwtAudience"] = "product-variant-tests-audience",
            ["TarhElahi:BaseUrl"] = "http://localhost:1337",
            ["TarhElahi:ServiceKey"] = "test-service-key-12345678901234567890"
        });
        builder.Services.AddPresentationServices(builder.Configuration);
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminFinancialReportsController).Assembly);
        builder.Services.AddSingleton(_dbOptions);
        builder.Services.AddScoped<ApplicationDbContext>(_ => new ApplicationDbContext(_dbOptions));
        builder.Services.AddSingleton(Mock.Of<ICartPricingClient>());
        builder.Services.AddAuthentication(authentication =>
        {
            authentication.DefaultScheme = TestAuthHandler.SchemeName;
            authentication.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
            authentication.DefaultChallengeScheme = TestAuthHandler.SchemeName;
            authentication.DefaultForbidScheme = TestAuthHandler.SchemeName;
        }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(TestAuthHandler.SchemeName, _ => { });

        var app = builder.Build();
        app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        return app;
    }

    private sealed class TestAuthHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "ProductVariantTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-UserId", out var userIdValues))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userIdValues.ToString()),
                new(AppClaimTypes.InternalUserId, userIdValues.ToString())
            };

            if (Request.Headers.TryGetValue("X-Test-ExternalUserId", out var extIdValues))
            {
                claims.Add(new(AppClaimTypes.DocumentId, extIdValues.ToString()));
                claims.Add(new(AppClaimTypes.StrapiId, extIdValues.ToString()));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
        }
    }
}
