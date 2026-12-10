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
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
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
        rowCost.TotalDiscountInNoor.Should().Be(rowCost.ItemDiscountInNoor + rowCost.CouponDiscountInNoor);
        rowCost.GiftAmountInNoor.Should().NotBeNull();
        rowCost.NetGiftConsumedInNoor.Should().Be(rowCost.GiftAmountInNoor - rowCost.RefundedGiftInNoor);
        rowCost.NetGiftConsumedInIrr.Should().Be(rowCost.NetGiftConsumedInNoor * rowCost.ReferenceRialPerNoor);
        rowCost.ItemContributionAfterGiftInIrr.Should().Be(rowCost.ProductProfitInIrr - rowCost.NetGiftConsumedInIrr);
        rowCost.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.CalculatedBeforeLogistics);
        rowCost.MissingComponents.Should().BeEmpty();
        rowNull.TotalDiscountInNoor.Should().Be(0m);
        rowNull.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.Incomplete);
        rowNull.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.SupplyCostComponent);
        rowNull.ItemContributionAfterGiftInIrr.Should().BeNull();
        rowNull.NetGiftConsumedInNoor.Should().Be(rowNull.GiftAmountInNoor - rowNull.RefundedGiftInNoor);

        (await client.GetAsync("/api/admin/reports/physical-order-margins")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var marginForbidden = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/physical-order-margins");
        marginForbidden.Headers.Add("X-Test-UserId", _regularAdmin.Id.Value.ToString());
        marginForbidden.Headers.Add("X-Test-ExternalUserId", _regularAdmin.ExternalUserId);
        (await client.SendAsync(marginForbidden)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var marginReq = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/physical-order-margins");
        marginReq.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        marginReq.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        var marginRes = await client.SendAsync(marginReq);
        marginRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var margins = JsonSerializer.Deserialize<PhysicalOrderMarginsReport>(
            await marginRes.Content.ReadAsStringAsync(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        margins!.TotalCount.Should().Be(1);
        margins.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(0);
        var order = margins.Items.Should().ContainSingle().Subject;
        order.CartId.Should().Be(cartId);
        order.ItemCount.Should().Be(2);
        order.ScopeId.Should().Be(FinancialScope.TarheElahi);
        order.NetItemsSalesInNoor.Should().Be(rowCost.NetSalesInNoor + rowNull.NetSalesInNoor);
        order.NetShippingRevenueInNoor.Should().Be(rowCost.CartNetShippingRevenueInNoor);
        order.PackagingAmountInNoor.Should().Be(rowCost.CartPackagingAmountInNoor);
        order.ActualCarrierCostIrr.Should().BeNull();
        order.HasPhysicalShipmentWithZeroShippingRevenue.Should().BeFalse();
        order.IsAdminFreeOrder.Should().BeFalse();
        order.TotalCogsInIrr.Should().BeNull();
        order.OrderContributionAfterGiftInIrr.Should().BeNull();
        order.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.Incomplete);
        order.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.SupplyCostComponent);

        (await client.GetAsync("/api/admin/reports/sales-profit-summary")).StatusCode
            .Should().Be(HttpStatusCode.Unauthorized);
        using var summaryForbidden = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/sales-profit-summary");
        summaryForbidden.Headers.Add("X-Test-UserId", _regularAdmin.Id.Value.ToString());
        summaryForbidden.Headers.Add("X-Test-ExternalUserId", _regularAdmin.ExternalUserId);
        (await client.SendAsync(summaryForbidden)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var summaryMissing = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/sales-profit-summary");
        summaryMissing.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        summaryMissing.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        (await client.SendAsync(summaryMissing)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var summaryFrom = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-2).ToString("O"));
        var summaryTo = Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("O"));
        using var summaryReq = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/admin/reports/sales-profit-summary?fromUtc={summaryFrom}&toUtc={summaryTo}");
        summaryReq.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        summaryReq.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        var summaryRes = await client.SendAsync(summaryReq);
        summaryRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var summary = JsonSerializer.Deserialize<SalesProfitSummaryReport>(
            await summaryRes.Content.ReadAsStringAsync(),
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        summary.Should().NotBeNull();
        summary!.Products.Should().NotContain(item => item.ExternalProductId == "course-pg-1");
        var summaryBook = summary.Products.Single(item => item.ExternalProductId == "prod-pg-1");
        summaryBook.ProductTitle.Should().Be("کتاب فیزیکی");
        summaryBook.ProfitBeforeGiftInIrr.Should().Be(rowCost.ProductProfitInIrr);
        summaryBook.NetSalesInIrr.Should().Be(rowCost.NetSalesInIrr);
        summaryBook.CogsInIrr.Should().Be(rowCost.CogsInIrr);
        summaryBook.IncompleteLineCount.Should().Be(0);
        var summaryMissingCost = summary.Products.Single(item => item.ExternalProductId == "prod-pg-null");
        summaryMissingCost.ProfitBeforeGiftInIrr.Should().BeNull();
        summaryMissingCost.NetSalesInNoor.Should().Be(rowNull.NetSalesInNoor);
        summaryMissingCost.IncompleteLineCount.Should().Be(1);
        if (summary.CompleteOrderCount == 0)
        {
            summary.ItemsProfitBeforeGiftInIrr.Should().BeNull();
            summary.ContributionAfterGiftInIrr.Should().BeNull();
            summary.NetItemsSalesInNoor.Should().BeNull();
        }

        var wideFrom = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-400).ToString("O"));
        var wideTo = Uri.EscapeDataString(DateTime.UtcNow.ToString("O"));
        using var summaryWide = new HttpRequestMessage(
            HttpMethod.Get,
            $"/api/admin/reports/sales-profit-summary?fromUtc={wideFrom}&toUtc={wideTo}");
        summaryWide.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        summaryWide.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        (await client.SendAsync(summaryWide)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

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

    [Fact]
    public async Task PhysicalOrderMargins_AreOneRowPerCart_ExcludeDigitalAndForeignScope_AndPreserveNulls()
    {
        if (string.IsNullOrWhiteSpace(_adminConnection))
        {
            return;
        }

        const decimal rate = 10000m;
        var boundary = new DateTime(
            DateTime.UtcNow.Year, DateTime.UtcNow.Month, DateTime.UtcNow.Day,
            DateTime.UtcNow.Hour, 0, 0, DateTimeKind.Utc);
        var old = DateTime.UtcNow.AddDays(-10);

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var seeded = new List<(Guid CartId, DateTime PurchasedAt)>();

        var multiTime = boundary.AddMinutes(2);
        var multi = AddCart(db, FinancialScope.TarheElahi, 40m, 8m, null,
        [
            ("book-margin", ProductItemType.Product, 2, 50m, 10m, 6m),
            ("pen-margin", ProductItemType.Product, 1, 40m, 0m, 4m)
        ]);
        var book = AddPurchase(db, multi, "book-margin", "کتاب", 2, 50m, 84m, multiTime, 10m, 6m, 2000m, rate, 54m, 30m);
        book.RecordCancellation(1, new PaymentShares(20m, 10m));
        AddPurchase(db, multi, "pen-margin", "خودکار", 1, 40m, 36m, multiTime, 0m, 4m, 0m, rate, 36m, 0m);
        db.Add(PhysicalProductCancellation.Create(
            Guid.NewGuid(), book, 1, new PaymentShares(20m, 10m), new PaymentShares(5m, 0m),
            PhysicalCancellationActor.Admin, _regularAdmin.Id, "لغو جزئی برای گزارش"));
        seeded.Add((multi.Id, multiTime));

        seeded.Add((AddSimple(db, "standard", boundary, 15m, 80m, 80m, 0m, 0m, 0m, 1000m, rate).CartId, boundary));
        seeded.Add((AddSimple(db, "gift-full", boundary.AddMinutes(3), 10m, 40m, 0m, 40m, 0m, 0m, 500m, rate).CartId, boundary.AddMinutes(3)));
        var partialRegular = AddSimple(db, "partial-regular", boundary.AddMinutes(4), 20m, 100m, 100m, 0m, 0m, 0m, 100m, rate, quantity: 2);
        partialRegular.RecordCancellation(1, new PaymentShares(40m, 0m));
        seeded.Add((partialRegular.CartId, boundary.AddMinutes(4)));
        var partialGift = AddSimple(db, "partial-gift", boundary.AddMinutes(5), 20m, 100m, 40m, 60m, 0m, 0m, 100m, rate, quantity: 2);
        partialGift.RecordCancellation(1, new PaymentShares(0m, 30m));
        seeded.Add((partialGift.CartId, boundary.AddMinutes(5)));

        var closed = AddSimple(db, "closed-parcel", boundary.AddMinutes(6), 20m, 100m, 70m, 30m, 0m, 0m, 250m, rate, quantity: 2);
        closed.MarkShipped("TRACK-CLOSED", PhysicalProductPurchase.ManualProvider);
        closed.MarkCarrierReturned(DateTime.UtcNow);
        closed.ResolveCarrierReturn(
            CarrierReturnResolution.ClosedWithoutSettlement, "بسته بدون تسویه", _regularAdmin.Id.Value, DateTime.UtcNow);
        closed.RecordClosedParcelRefund(new PaymentShares(30m, 10m), DateTime.UtcNow);
        seeded.Add((closed.CartId, boundary.AddMinutes(6)));

        var nullDiscountTime = boundary.AddMinutes(7);
        var nullDiscountCart = AddCart(db, FinancialScope.TarheElahi, 20m, 2m, null,
        [
            ("known-discount", ProductItemType.Product, 1, 100m, 5m, 5m),
            ("missing-discount", ProductItemType.Product, 1, 40m, 0m, 0m)
        ]);
        AddPurchase(db, nullDiscountCart, "known-discount", "تخفیف‌دار", 1, 100m, 90m, nullDiscountTime, 5m, 5m, 10m, rate, 90m, 0m);
        AddPurchase(db, nullDiscountCart, "missing-discount", "بدون اسنپ‌شات تخفیف", 1, 40m, 40m, nullDiscountTime, null, null, 10m, rate, 40m, 0m);
        seeded.Add((nullDiscountCart.Id, nullDiscountTime));

        var legacyCart = AddCart(db, FinancialScope.TarheElahi, 12m, 1m, null,
            [("legacy-line", ProductItemType.Product, 1, 25m, 0m, 0m)]);
        AddPurchase(db, legacyCart, "legacy-line", "قدیمی", 1, 25m, 25m, boundary.AddMinutes(8), null, null, null, null, null, null);
        seeded.Add((legacyCart.Id, boundary.AddMinutes(8)));

        seeded.Add((AddSimple(db, "negative-cost", boundary.AddMinutes(9), 12m, 10m, 10m, 0m, 0m, 0m, -5m, rate).CartId, boundary.AddMinutes(9)));
        seeded.Add((AddSimple(db, "missing-rate", boundary.AddMinutes(10), 12m, 10m, 10m, 0m, 0m, 0m, 100m, null).CartId, boundary.AddMinutes(10)));
        var zeroShipping = AddSimple(db, "zero-shipping", old, 0m, 20m, 20m, 0m, 0m, 0m, 100m, rate);
        seeded.Add((zeroShipping.CartId, old));

        var adminFree = AddCart(db, FinancialScope.TarheElahi, 25m, 5m, "هدیه مدیریت",
            [("admin-free", ProductItemType.Product, 1, 60m, 0m, 0m)]);
        var adminPurchase = AddPurchase(
            db, adminFree, "admin-free", "رایگان", 1, 60m, 0m, boundary.AddMinutes(11), 0m, 0m, 1000m, rate, 0m, 0m);
        adminPurchase.MarkFree(Guid.NewGuid());
        seeded.Add((adminFree.Id, boundary.AddMinutes(11)));

        var digital = AddCart(db, FinancialScope.TarheElahi, 0m, null, null,
            [("course-margin-only", ProductItemType.Course, 1, 100m, 0m, 0m)]);
        var course = CoursePurchase.Create(
            _buyer.Id, ProductSnapshot.Create("course-margin-only", "دوره فقط دیجیتال", 100m), FinancialScope.TarheElahi);
        course.AttachToCart(digital.Id);
        course.MarkDebited(Guid.NewGuid());
        db.Add(course);

        var foreign = AddSimple(db, "foreign-zero", boundary.AddMinutes(12), 0m, 15m, 15m, 0m, 0m, 0m, 100m, rate, scopeId: FinancialScope.BuyMoney);

        await db.SaveChangesAsync();

        var reader = scope.ServiceProvider.GetRequiredService<IPhysicalOrderMarginsReportReader>();
        var linesReader = scope.ServiceProvider.GetRequiredService<IProductSalesLinesReportReader>();
        var report = await reader.GetAsync(new PhysicalOrderMarginsFilter(Page: 1, PageSize: 20), default);

        report.TotalCount.Should().Be(12);
        report.Page.Should().Be(1);
        report.PageSize.Should().Be(20);
        report.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(2);
        report.Items.Should().OnlyContain(item => item.ScopeId == FinancialScope.TarheElahi);
        report.Items.Select(item => item.CartId).Should().NotContain(digital.Id).And.NotContain(foreign.CartId);
        report.Items.Select(item => item.PurchasedAtUtc).Should().BeInDescendingOrder();
        report.Items[0].CartId.Should().Be(adminFree.Id);
        report.Items[^1].CartId.Should().Be(zeroShipping.CartId);

        var multiOrder = report.Items.Single(item => item.CartId == multi.Id);
        multiOrder.ItemCount.Should().Be(2);
        multiOrder.TotalNetQuantity.Should().Be(2);
        multiOrder.NetItemsSalesInNoor.Should().Be(90m);
        multiOrder.NetItemsSalesInIrr.Should().Be(900_000m);
        multiOrder.TotalDiscountInNoor.Should().Be(20m);
        multiOrder.NetGiftConsumedInNoor.Should().Be(20m);
        multiOrder.NetGiftConsumedInIrr.Should().Be(200_000m);
        multiOrder.TotalCogsInIrr.Should().Be(2_000m);
        multiOrder.ItemsProfitBeforeIncentivesInIrr.Should().Be(898_000m);
        multiOrder.OrderContributionAfterGiftInIrr.Should().Be(698_000m);
        multiOrder.NetShippingRevenueInNoor.Should().Be(35m);
        multiOrder.PackagingAmountInNoor.Should().Be(8m);
        multiOrder.ActualCarrierCostIrr.Should().BeNull();
        multiOrder.HasPhysicalShipmentWithZeroShippingRevenue.Should().BeFalse();
        multiOrder.IsAdminFreeOrder.Should().BeFalse();
        multiOrder.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.CalculatedBeforeLogistics);
        multiOrder.MissingComponents.Should().BeEmpty();

        report.Items.Single(item => item.CartId == partialRegular.CartId).Should().BeEquivalentTo(new
        {
            ItemCount = 1,
            TotalNetQuantity = 1,
            NetItemsSalesInNoor = 60m,
            TotalCogsInIrr = 100m,
            NetGiftConsumedInNoor = 0m,
            OrderContributionAfterGiftInIrr = 599_900m
        }, options => options.ExcludingMissingMembers());
        var closedOrder = report.Items.Single(item => item.CartId == closed.CartId);
        closedOrder.TotalNetQuantity.Should().Be(2);
        closedOrder.NetItemsSalesInNoor.Should().Be(60m);
        closedOrder.TotalCogsInIrr.Should().Be(500m);
        closedOrder.NetGiftConsumedInNoor.Should().Be(20m);
        closedOrder.OrderContributionAfterGiftInIrr.Should().Be(399_500m);
        report.Items.Single(item => item.CartId == partialGift.CartId).OrderContributionAfterGiftInIrr.Should().Be(399_900m);
        report.Items.Single(item => item.CartId == partialGift.CartId).NetGiftConsumedInNoor.Should().Be(30m);
        report.Items.Single(item => item.CartId == partialGift.CartId).TotalNetQuantity.Should().Be(1);

        var fullGiftOrder = report.Items.Single(item => item.PurchasedAtUtc == boundary.AddMinutes(3));
        fullGiftOrder.NetGiftConsumedInNoor.Should().Be(40m);
        fullGiftOrder.OrderContributionAfterGiftInIrr.Should().Be(-500m);
        report.Items.Single(item => item.CartId == zeroShipping.CartId).HasPhysicalShipmentWithZeroShippingRevenue.Should().BeTrue();
        var adminOrder = report.Items.Single(item => item.CartId == adminFree.Id);
        adminOrder.IsAdminFreeOrder.Should().BeTrue();
        adminOrder.HasPhysicalShipmentWithZeroShippingRevenue.Should().BeTrue();
        adminOrder.NetShippingRevenueInNoor.Should().Be(0m);
        adminOrder.PackagingAmountInNoor.Should().Be(0m);
        adminOrder.OrderContributionAfterGiftInIrr.Should().Be(-1000m);

        var incompleteDiscount = report.Items.Single(item => item.CartId == nullDiscountCart.Id);
        incompleteDiscount.TotalDiscountInNoor.Should().BeNull();
        incompleteDiscount.OrderContributionAfterGiftInIrr.Should().Be(1_299_980m);
        incompleteDiscount.MissingComponents.Should().BeEmpty();

        var legacyOrder = report.Items.Single(item => item.CartId == legacyCart.Id);
        legacyOrder.NetItemsSalesInNoor.Should().Be(25m);
        legacyOrder.NetItemsSalesInIrr.Should().BeNull();
        legacyOrder.TotalDiscountInNoor.Should().BeNull();
        legacyOrder.NetGiftConsumedInNoor.Should().BeNull();
        legacyOrder.TotalCogsInIrr.Should().BeNull();
        legacyOrder.OrderContributionAfterGiftInIrr.Should().BeNull();
        legacyOrder.MissingComponents.Should().Equal(
            PhysicalProductProfitCalculator.SupplyCostComponent,
            PhysicalProductProfitCalculator.ReferenceRateComponent,
            PhysicalProductProfitCalculator.GiftAllocationComponent);

        var negativeOrder = report.Items.Single(item => item.PurchasedAtUtc == boundary.AddMinutes(9));
        negativeOrder.TotalCogsInIrr.Should().BeNull();
        negativeOrder.NetItemsSalesInIrr.Should().Be(100_000m);
        negativeOrder.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.SupplyCostComponent);
        var missingRateOrder = report.Items.Single(item => item.PurchasedAtUtc == boundary.AddMinutes(10));
        missingRateOrder.TotalCogsInIrr.Should().Be(100m);
        missingRateOrder.NetGiftConsumedInNoor.Should().Be(0m);
        missingRateOrder.NetGiftConsumedInIrr.Should().BeNull();
        missingRateOrder.NetItemsSalesInIrr.Should().BeNull();
        missingRateOrder.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.ReferenceRateComponent);

        var oldWindow = await reader.GetAsync(new PhysicalOrderMarginsFilter(old.AddHours(-1), old.AddHours(1)), default);
        oldWindow.TotalCount.Should().Be(1);
        oldWindow.Items.Single().CartId.Should().Be(zeroShipping.CartId);
        oldWindow.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(1);

        var recentWindow = await reader.GetAsync(
            new PhysicalOrderMarginsFilter(boundary, DateTime.UtcNow.AddHours(1)), default);
        recentWindow.TotalCount.Should().Be(11);
        recentWindow.Items.Should().NotContain(item => item.CartId == zeroShipping.CartId);
        recentWindow.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(1);

        var halfOpen = await reader.GetAsync(new PhysicalOrderMarginsFilter(boundary, boundary.AddMinutes(1)), default);
        halfOpen.Items.Should().ContainSingle().Which.CartId.Should().Be(seeded.Single(item => item.PurchasedAt == boundary).CartId);
        (await reader.GetAsync(new PhysicalOrderMarginsFilter(ToUtc: boundary), default)).Items
            .Should().NotContain(item => item.PurchasedAtUtc == boundary);

        var foreignReport = await reader.GetAsync(
            new PhysicalOrderMarginsFilter(ScopeId: FinancialScope.BuyMoney), default);
        foreignReport.TotalCount.Should().Be(1);
        foreignReport.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(1);
        foreignReport.Items.Single().CartId.Should().Be(foreign.CartId);
        foreignReport.Items.Single().HasPhysicalShipmentWithZeroShippingRevenue.Should().BeTrue();

        var firstPage = await reader.GetAsync(new PhysicalOrderMarginsFilter(Page: 1, PageSize: 5), default);
        var secondPage = await reader.GetAsync(new PhysicalOrderMarginsFilter(Page: 2, PageSize: 5), default);
        firstPage.TotalCount.Should().Be(12);
        firstPage.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(2);
        firstPage.Items.Should().HaveCount(5);
        secondPage.Items.Select(item => item.CartId).Should().NotIntersectWith(firstPage.Items.Select(item => item.CartId));

        var linePage = await linesReader.GetProductSalesLinesAsync(
            new ProductSalesLinesFilter(ScopeId: FinancialScope.TarheElahi, Page: 1, PageSize: 100), default);
        linePage.TotalCount.Should().Be(14);
        var legacyLine = linePage.Items.Single(item => item.ExternalProductId == "legacy-line");
        legacyLine.GiftAmountInNoor.Should().BeNull();
        legacyLine.ItemDiscountInNoor.Should().BeNull();
        legacyLine.CouponDiscountInNoor.Should().BeNull();
        legacyLine.UnitSupplyCostAmount.Should().BeNull();
        legacyLine.ReferenceRialPerNoor.Should().BeNull();
        legacyLine.TotalDiscountInNoor.Should().BeNull();
        legacyLine.NetGiftConsumedInNoor.Should().BeNull();
        legacyLine.CogsInIrr.Should().BeNull();
        legacyLine.ProductProfitInIrr.Should().BeNull();
        legacyLine.ProfitCalculationStatus.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCostAndReferenceRate);
        legacyLine.MissingComponents.Should().Equal(
            PhysicalProductProfitCalculator.SupplyCostComponent,
            PhysicalProductProfitCalculator.ReferenceRateComponent,
            PhysicalProductProfitCalculator.GiftAllocationComponent);
        var negativeLine = linePage.Items.Single(item => item.ExternalProductId == "negative-cost");
        negativeLine.UnitSupplyCostAmount.Should().Be(-5m);
        negativeLine.CogsInIrr.Should().BeNull();
        negativeLine.ProfitCalculationStatus.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCost);
        linePage.Items.Single(item => item.ExternalProductId == "pen-margin").CogsInIrr.Should().Be(0m);
        linePage.Items.Single(item => item.ExternalProductId == "missing-discount").TotalDiscountInNoor.Should().BeNull();
        var closedLine = linePage.Items.Single(item => item.ExternalProductId == "closed-parcel");
        closedLine.CancelledQuantity.Should().Be(0);
        closedLine.NetQuantity.Should().Be(2);
        closedLine.NetSalesInNoor.Should().Be(60m);
        closedLine.CogsInIrr.Should().Be(500m);
        linePage.Items.Should().NotContain(item => item.ExternalProductId == "course-margin-only");

        var searchBySku = await linesReader.GetProductSalesLinesAsync(
            new ProductSalesLinesFilter(ScopeId: FinancialScope.TarheElahi, Search: "PEN-MAR", Page: 1, PageSize: 20), default);
        searchBySku.Items.Should().ContainSingle(item => item.ExternalProductId == "pen-margin");

        var searchByTitle = await linesReader.GetProductSalesLinesAsync(
            new ProductSalesLinesFilter(ScopeId: FinancialScope.TarheElahi, Search: "legacy", Page: 1, PageSize: 20), default);
        searchByTitle.Items.Should().Contain(item => item.ExternalProductId == "legacy-line");

        await using var app = await BuildTestAppAsync();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        (await client.GetAsync("/api/admin/reports/physical-order-margins")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        using var forbidden = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/physical-order-margins");
        forbidden.Headers.Add("X-Test-UserId", _regularAdmin.Id.Value.ToString());
        forbidden.Headers.Add("X-Test-ExternalUserId", _regularAdmin.ExternalUserId);
        (await client.SendAsync(forbidden)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        using var invalid = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/physical-order-margins?scopeId=OTHER");
        invalid.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        invalid.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        (await client.SendAsync(invalid)).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        using var ok = new HttpRequestMessage(HttpMethod.Get, "/api/admin/reports/physical-order-margins?page=1&pageSize=20");
        ok.Headers.Add("X-Test-UserId", _financeAdmin.Id.Value.ToString());
        ok.Headers.Add("X-Test-ExternalUserId", _financeAdmin.ExternalUserId);
        var okRes = await client.SendAsync(ok);
        okRes.StatusCode.Should().Be(HttpStatusCode.OK);
        var body = JsonSerializer.Deserialize<PhysicalOrderMarginsReport>(
            await okRes.Content.ReadAsStringAsync(), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        body!.Items.Single(item => item.CartId == multi.Id).OrderContributionAfterGiftInIrr.Should().Be(698_000m);
        body.Items.Single(item => item.CartId == multi.Id).NetShippingRevenueInNoor.Should().Be(35m);
        body.Summary.PhysicalOrdersWithZeroShippingRevenueCount.Should().Be(2);
    }

    private Cart AddCart(
        ApplicationDbContext db,
        string scopeId,
        decimal shipping,
        decimal? packaging,
        string? freeReason,
        IReadOnlyList<(string Sku, ProductItemType Type, int Qty, decimal UnitPrice, decimal ItemDiscount, decimal CouponDiscount)> items)
    {
        var inputs = items.Select(item => new CartItemInput(item.Sku, item.Type, item.Qty)).ToArray();
        var cart = freeReason is null
            ? Cart.Create(Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, inputs, null, scopeId)
            : Cart.CreateAdminOrder(
                Guid.NewGuid(), _buyer.Id.Value, _buyer.ExternalUserId, inputs, _regularAdmin.Id.Value, freeReason, scopeId);
        cart.SetQuote(
            items.Select(item => new CartQuoteItem(
                item.Sku,
                item.Sku,
                item.UnitPrice,
                item.ItemDiscount,
                item.CouponDiscount,
                item.UnitPrice * item.Qty - item.ItemDiscount - item.CouponDiscount,
                item.Type,
                null,
                item.Qty)).ToArray(),
            shippingAmountInNoor: shipping,
            packagingAmountInNoor: packaging);
        cart.MarkPaid();
        db.Add(cart);
        return cart;
    }

    private PhysicalProductPurchase AddSimple(
        ApplicationDbContext db,
        string sku,
        DateTime purchasedAt,
        decimal shipping,
        decimal paid,
        decimal? regular,
        decimal? gift,
        decimal? itemDiscount,
        decimal? couponDiscount,
        decimal? cost,
        decimal? rate,
        int quantity = 1,
        string? scopeId = null)
    {
        var scope = scopeId ?? FinancialScope.TarheElahi;
        var unitPrice = paid;
        var cart = AddCart(db, scope, shipping, 1m, null,
            [(sku, ProductItemType.Product, quantity, unitPrice, itemDiscount ?? 0m, couponDiscount ?? 0m)]);
        return AddPurchase(db, cart, sku, sku, quantity, unitPrice, paid, purchasedAt, itemDiscount, couponDiscount, cost, rate, regular, gift);
    }

    private PhysicalProductPurchase AddPurchase(
        ApplicationDbContext db,
        Cart cart,
        string sku,
        string title,
        int quantity,
        decimal unitPrice,
        decimal paid,
        DateTime purchasedAt,
        decimal? itemDiscount,
        decimal? couponDiscount,
        decimal? cost,
        decimal? rate,
        decimal? regular,
        decimal? gift)
    {
        var purchase = PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(),
            cart.Id,
            _buyer.Id,
            sku,
            title,
            quantity,
            unitPrice,
            paid,
            cart.ScopeId,
            referenceRialPerNoorAtPurchaseTime: rate,
            itemDiscountInNoor: itemDiscount,
            couponDiscountInNoor: couponDiscount,
            unitSupplyCostAmount: cost,
            unitSupplyCostCurrency: cost is null ? null : "IRR");
        if (regular is decimal regularAmount && gift is decimal giftAmount)
        {
            purchase.RecordPaymentShares(new PaymentShares(regularAmount, giftAmount));
            if (paid > 0)
            {
                purchase.MarkDebited(Guid.NewGuid());
            }
        }

        SetCreatedAt(purchase, purchasedAt);
        db.Add(purchase);
        return purchase;
    }

    private static void SetCreatedAt(object entity, DateTime utc) =>
        entity.GetType().GetProperty(nameof(PhysicalProductPurchase.CreatedAtUtc))!
            .SetValue(entity, DateTime.SpecifyKind(utc, DateTimeKind.Utc));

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
