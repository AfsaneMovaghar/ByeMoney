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
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Interfaces;
using ByeMoney.Application.Modules.Purchases.PhysicalCancellations.Services;
using ByeMoney.Application.Modules.Purchases.Reports;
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
using ByeMoney.Domain.Modules.Wallet;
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

public sealed class SalesProfitSnapshotPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "sales_profit_pg_" + Guid.NewGuid().ToString("N");
    private readonly User _buyer = User.CreateFromStrapi(
        "profit-buyer-" + Guid.NewGuid().ToString("N"),
        firstName: "Ali",
        lastName: "Rezaei",
        confirmed: true);
    private readonly User _financeAdmin = User.CreateFromStrapi(
        "profit-finance-" + Guid.NewGuid().ToString("N"),
        confirmed: true);
    private readonly User _regularAdmin = User.CreateFromStrapi(
        "profit-regular-admin-" + Guid.NewGuid().ToString("N"),
        confirmed: true);

    private ServiceProvider _provider = null!;
    private DbContextOptions<ApplicationDbContext> _dbOptions = null!;
    private string _adminConnection = null!;

    public async Task InitializeAsync()
    {
        var testConnection = Environment.GetEnvironmentVariable("BYEMONEY_TEST_CONNECTION_STRING");
        if (string.IsNullOrWhiteSpace(testConnection))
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

        _adminConnection = testConnection;

        await using (var connection = new NpgsqlConnection(_adminConnection))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(_adminConnection) { SearchPath = _schema, Pooling = false };
        var testConfig = new ConfigurationBuilder()
            .SetBasePath(Path.Combine(directory!.FullName, "src", "ByeMoney.API"))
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

        var services = new ServiceCollection()
            .AddSingleton(_dbOptions)
            .AddDbContext<ApplicationDbContext>(options => options.UseNpgsql(builder.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema)))
            .AddApplicationServices()
            .AddInfrastructureServices(testConfig)
            .AddSingleton(Mock.Of<ICartPricingClient>())
            .BuildServiceProvider();

        _provider = services;

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();

        db.AddRange(_buyer, _financeAdmin, _regularAdmin);
        db.Add(UserRole.Create(_financeAdmin.Id, RoleConfiguration.FinanceAdminRoleId));
        db.Add(UserRole.Create(_regularAdmin.Id, RoleConfiguration.AdminRoleId));
        await db.SaveChangesAsync();

        var credit = scope.ServiceProvider.GetRequiredService<INoorCreditService>();
        await credit.CreditAsync(new NoorCreditRequest(
            FinancialScope.TarheElahi, _buyer.Id, 1000m, LedgerBalanceType.Regular,
            LedgerReferenceType.AdminGrant, "pg-test-reg"), default);
        await db.SaveChangesAsync();
        await credit.CreditAsync(new NoorCreditRequest(
            FinancialScope.TarheElahi, _buyer.Id, 200m, LedgerBalanceType.Gift,
            LedgerReferenceType.AdminGrant, "pg-test-gift"), default);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
        }

        if (!string.IsNullOrWhiteSpace(_adminConnection))
        {
            await using var connection = new NpgsqlConnection(_adminConnection);
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", connection);
            await command.ExecuteNonQueryAsync();
        }
    }

    [Fact]
    public async Task EndToEnd_PhysicalProductProfitSnapshot_Cancellation_Rbac_And_NonDisclosure()
    {
        if (string.IsNullOrWhiteSpace(_adminConnection))
        {
            return;
        }

        var cartId = Guid.NewGuid();
        var address = new ShippingAddress("v1", "تهران", "تهران", "1234567890", "خیابان انقلاب پلاک ۱", "علی رضایی", "09120000000", "city-1");
        var pricingMock = new Mock<ICartPricingClient>();
        pricingMock
            .Setup(x => x.PrepareAsync(It.IsAny<CartQuoteRequest>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((CartQuoteRequest req, CancellationToken _) => Result<CartQuote>.Success(new CartQuote(
                req.CartId,
                req.BuyerExternalUserId,
                req.CouponCode,
                [
                    new("course-pg-1", "دوره آزمایشی", 100m, 0m, 0m, 100m, ProductItemType.Course, null, 1, null, null, null),
                    new("prod-pg-1", "کتاب فیزیکی", 100m, 10m, 20m, 170m, ProductItemType.Product, null, 2, new ParcelFacts(300, 20, 15, 10, 1700000, false, 4), 450000m, "IRR"),
                    new("prod-pg-null", "کتاب بدون هزینه", 50m, 0m, 0m, 50m, ProductItemType.Product, null, 1, new ParcelFacts(100, 15, 10, 5, 500000, false, 4), null, null),
                ],
                350m, 10m, 20m, 25m, "برآورد پستکس", 345m, address, "ramsar", "رامسر", null,
                PackagingAmountInNoor: 5m,
                EstimatedCarrierCostIrr: 200000m)));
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
        var expectedRate = await settings.GetRialToNoorConversionRateAsync(default);
        var itemsInput = new[]
        {
            new CartItemInput("course-pg-1", ProductItemType.Course, 1),
            new CartItemInput("prod-pg-1", ProductItemType.Product, 2),
            new CartItemInput("prod-pg-null", ProductItemType.Product, 1),
        };

        var prep = await cartService.PrepareAsync(_buyer.Id.Value, cartId, itemsInput, "OFF20", default);
        prep.IsSuccess.Should().BeTrue(prep.ErrorMessage ?? prep.ErrorCode);

        var pay = await cartService.PurchaseAsync(_buyer.Id.Value, cartId, default);
        pay.IsSuccess.Should().BeTrue(pay.ErrorMessage ?? pay.ErrorCode);

        // Retry purchase -> idempotent, no duplicate snapshot
        var payRetry = await cartService.PurchaseAsync(_buyer.Id.Value, cartId, default);
        payRetry.IsSuccess.Should().BeTrue();

        // Partial cancellation: 1 of 2 units of prod-pg-1
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var p1 = await db.Set<PhysicalProductPurchase>().AsNoTracking().SingleAsync(x => x.CartId == cartId && x.ExternalProductId == "prod-pg-1");
        var cancelService = scope.ServiceProvider.GetRequiredService<PhysicalCancellationService>();
        var cancelOpId = Guid.NewGuid();
        var cancelRes = await cancelService.CancelForAdminAsync(_regularAdmin.Id.Value, p1.Id.Value, 1, cancelOpId, "لغو جزئی تست", default);
        cancelRes.IsSuccess.Should().BeTrue();

        // Retry cancellation with same operationId -> idempotent
        var cancelRetry = await cancelService.CancelForAdminAsync(_regularAdmin.Id.Value, p1.Id.Value, 1, cancelOpId, "لغو جزئی تست", default);
        cancelRetry.IsSuccess.Should().BeTrue();

        await using var app = await BuildTestAppAsync();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };

        // 1. Unauthenticated -> 401
        var unauth = await client.GetAsync("/api/admin/reports/product-sales-lines");
        unauth.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // 2. Regular Admin without FinanceAdmin -> 403 (real RBAC from Postgres)
        using var adminReq = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/product-sales-lines");
        adminReq.Headers.Add("X-Test-UserId", _regularAdmin.Id.Value.ToString());
        adminReq.Headers.Add("X-Test-ExternalUserId", _regularAdmin.ExternalUserId);
        var forbiddenRes = await client.SendAsync(adminReq);
        forbiddenRes.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // 3. FinanceAdmin -> 200, only physical products, null preserved, course excluded
        using var finReq = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/product-sales-lines?page=1&pageSize=20");
        finReq.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        finReq.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        var okRes = await client.SendAsync(finReq);
        okRes.StatusCode.Should().Be(HttpStatusCode.OK);

        var json = await okRes.Content.ReadAsStringAsync();
        var page = JsonSerializer.Deserialize<PurchasePage<ProductSalesLineReportItem>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        page.Should().NotBeNull();
        page!.TotalCount.Should().Be(2);
        page.Items.Should().NotContain(x => x.ExternalProductId == "course-pg-1");

        var rowCost = page.Items.Single(x => x.ExternalProductId == "prod-pg-1");
        rowCost.Quantity.Should().Be(2);
        rowCost.CancelledQuantity.Should().Be(1);
        rowCost.UnitPriceInNoor.Should().Be(100m);
        rowCost.GrossTotalInNoor.Should().Be(200m);
        rowCost.ItemDiscountInNoor.Should().Be(10m);
        rowCost.CouponDiscountInNoor.Should().Be(20m);
        rowCost.FinalPaidInNoor.Should().Be(170m);
        rowCost.UnitSupplyCostAmount.Should().Be(450000m);
        rowCost.UnitSupplyCostCurrency.Should().Be("IRR");
        rowCost.ReferenceRialPerNoor.Should().Be(expectedRate);
        rowCost.CartShippingChargedInNoor.Should().Be(25m);
        rowCost.CartPackagingAmountInNoor.Should().Be(5m);
        rowCost.CartEstimatedCarrierCostIrr.Should().Be(200000m);
        rowCost.CartActualCarrierCostIrr.Should().BeNull();
        rowCost.ProfitCalculationStatus.Should().Be(PhysicalProductProfitCalculator.Calculated);
        rowCost.NetQuantity.Should().Be(rowCost.Quantity - rowCost.CancelledQuantity);
        rowCost.NetSalesInNoor.Should().Be(rowCost.FinalPaidInNoor - rowCost.RefundedRegularInNoor - rowCost.RefundedGiftInNoor);
        rowCost.CogsInIrr.Should().Be(rowCost.NetQuantity * rowCost.UnitSupplyCostAmount);
        rowCost.NetSalesInIrr.Should().Be(rowCost.NetSalesInNoor * rowCost.ReferenceRialPerNoor);
        rowCost.ProductProfitInIrr.Should().Be(rowCost.NetSalesInIrr - rowCost.CogsInIrr);
        rowCost.CartNetShippingRevenueInNoor.Should().Be(
            rowCost.CartShippingChargedInNoor - rowCost.CartRefundedShippingAmountInNoor);

        var rowNull = page.Items.Single(x => x.ExternalProductId == "prod-pg-null");
        rowNull.UnitSupplyCostAmount.Should().BeNull();
        rowNull.UnitSupplyCostCurrency.Should().BeNull();
        rowNull.ProfitCalculationStatus.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCost);
        rowNull.ProductProfitInIrr.Should().BeNull();
        rowNull.CogsInIrr.Should().BeNull();
        rowNull.NetSalesInIrr.Should().Be(rowNull.NetSalesInNoor * expectedRate);
        rowNull.CartShippingChargedInNoor.Should().Be(rowCost.CartShippingChargedInNoor);
        rowNull.CartRefundedShippingAmountInNoor.Should().Be(rowCost.CartRefundedShippingAmountInNoor);
        rowNull.CartNetShippingRevenueInNoor.Should().Be(rowCost.CartNetShippingRevenueInNoor);

        // 4. Customer order endpoint -> must NOT disclose supply cost or carrier cost
        using var myOrderReq = new HttpRequestMessage(HttpMethod.Get, $"/api/me/orders/cart:{cartId}");
        myOrderReq.Headers.Add("X-Test-UserId", _buyer.Id.Value.ToString());
        myOrderReq.Headers.Add("X-Test-ExternalUserId", _buyer.ExternalUserId);
        var myOrderRes = await client.SendAsync(myOrderReq);
        myOrderRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var myOrderJson = await myOrderRes.Content.ReadAsStringAsync();
        myOrderJson.Should().NotContain("unitSupplyCost");
        myOrderJson.Should().NotContain("actualCarrierCost");
        myOrderJson.Should().NotContain("estimatedCarrierCost");
    }

    private async Task<WebApplication> BuildTestAppAsync()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseDefaultServiceProvider(settings => settings.ValidateOnBuild = false);
        builder.Logging.ClearProviders();
        var connStr = new NpgsqlConnectionStringBuilder(_adminConnection) { SearchPath = _schema, Pooling = false }.ConnectionString;
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = connStr,
            ["Strapi:JwtSecret"] = "sales-profit-tests-only-secret-at-least-32-bytes",
            ["Strapi:JwtIssuer"] = "sales-profit-tests-issuer",
            ["Strapi:JwtAudience"] = "sales-profit-tests-audience",
            ["TarhElahi:BaseUrl"] = "http://localhost:1337",
            ["TarhElahi:ServiceKey"] = "test-service-key-12345678901234567890",
        });

        builder.Services.AddPresentationServices(builder.Configuration);
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminFinancialReportsController).Assembly);
        builder.Services.AddSingleton(_dbOptions);
        builder.Services.AddScoped<ApplicationDbContext>();
        builder.Services.AddAuthentication(authentication =>
        {
            authentication.DefaultScheme = "Test";
            authentication.DefaultAuthenticateScheme = "Test";
            authentication.DefaultChallengeScheme = "Test";
            authentication.DefaultForbidScheme = "Test";
        }).AddScheme<AuthenticationSchemeOptions, TestAuthHandler>("Test", _ => { });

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
        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Request.Headers.TryGetValue("X-Test-UserId", out var userIdValues))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, userIdValues.ToString()),
                new(AppClaimTypes.InternalUserId, userIdValues.ToString()),
            };

            if (Request.Headers.TryGetValue("X-Test-ExternalUserId", out var extIdValues))
            {
                claims.Add(new(AppClaimTypes.DocumentId, extIdValues.ToString()));
                claims.Add(new(AppClaimTypes.StrapiId, extIdValues.ToString()));
            }

            if (Request.Headers.TryGetValue("X-Test-Permissions", out var perms))
            {
                foreach (var p in perms.ToString().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    claims.Add(new Claim(AppClaimTypes.Permission, p));
                }
            }

            var identity = new ClaimsIdentity(claims, "Test");
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), "Test")));
        }
    }
}
