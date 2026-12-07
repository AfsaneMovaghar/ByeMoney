using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using ByeMoney.API;
using ByeMoney.API.Controllers;
using ByeMoney.API.Middleware;
using ByeMoney.Application;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Application.Modules.Wallet.Interfaces;
using ByeMoney.Application.Modules.Wallet.Queries.GetAdminLedgerTransactions;
using ByeMoney.Application.Modules.Wallet.Transactions.DTOs;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Domain.Modules.Identity.Permissions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using ByeMoney.Infrastructure;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using MediatR;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed class AdminLedgerTransactionsPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "admin_ledger_tx_" + Guid.NewGuid().ToString("N");
    private readonly User _buyerOne = User.CreateFromStrapi(
        "admin-ledger-u1-" + Guid.NewGuid().ToString("N"),
        firstName: "Sara",
        lastName: "Mohammadi",
        confirmed: true);
    private readonly User _buyerTwo = User.CreateFromStrapi(
        "admin-ledger-u2-" + Guid.NewGuid().ToString("N"),
        confirmed: true);
    private readonly User _otherScopeBuyer = User.CreateFromStrapi(
        "admin-ledger-other-scope-" + Guid.NewGuid().ToString("N"),
        firstName: "Other",
        lastName: "Scope",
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
        _dbOptions = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(builder.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema))
            .Options;

        var services = new ServiceCollection()
            .AddLogging()
            .AddApplicationServices()
            .AddInfrastructureServices(configuration);
        services.AddDbContext<ApplicationDbContext>(options =>
            options.UseNpgsql(builder.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema)));
        _provider = services.BuildServiceProvider();

        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        await db.Database.MigrateAsync();
        db.AddRange(_buyerOne, _buyerTwo, _otherScopeBuyer);
        db.Add(ByeMoney.Domain.Modules.Wallet.Accounts.Account.CreateSystemAccount(
            FinancialScope.BuyMoney,
            ByeMoney.Domain.Modules.Wallet.Accounts.AccountId.New()));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        if (_provider is null)
        {
            return;
        }

        await _provider.DisposeAsync();
        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", connection);
        await command.ExecuteNonQueryAsync();
    }

    [PostgresFact]
    public async Task AggregatesRegularAndGift_FiltersOrdersAndPaginates_AndIsolatesScope()
    {
        var gatewayTopUp = TopUpRequest.CreateGateway(_buyerOne.Id, 100m, 10000m, FinancialScope.TarheElahi);
        var cardTopUp = TopUpRequest.CreateAdminCardToCard(
            _buyerTwo.Id, _buyerOne.Id, 40m, 10000m, null, "idem-" + Guid.NewGuid().ToString("N"), FinancialScope.TarheElahi);
        var cart = Cart.Create(
            Guid.NewGuid(),
            _buyerOne.Id.Value,
            _buyerOne.ExternalUserId,
            ["course-1"],
            null,
            FinancialScope.TarheElahi);

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.AddRange(gatewayTopUp, cardTopUp, cart);
            await db.SaveChangesAsync();
        }

        var t1 = new DateTime(2026, 10, 10, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 10, 10, 11, 0, 0, DateTimeKind.Utc);
        var t3 = new DateTime(2026, 10, 10, 12, 0, 0, DateTimeKind.Utc);
        var t4 = new DateTime(2026, 10, 10, 13, 0, 0, DateTimeKind.Utc);

        var tx1 = await CreditAsync(_buyerOne.Id, FinancialScope.TarheElahi, 100m, LedgerBalanceType.Regular, LedgerReferenceType.TopUp, gatewayTopUp.Id.ToString(), t1);
        var tx2 = await CreditAsync(_buyerOne.Id, FinancialScope.TarheElahi, 30m, LedgerBalanceType.Gift, LedgerReferenceType.AdminGrant, null, t2);
        var tx3 = await DebitPurchaseAsync(_buyerOne.Id, FinancialScope.TarheElahi, 50m, cart.Id, t3);
        var tx4 = await CreditAsync(_buyerTwo.Id, FinancialScope.TarheElahi, 40m, LedgerBalanceType.Regular, LedgerReferenceType.TopUp, cardTopUp.Id.ToString(), t4);

        // Other scope transaction must never appear
        await CreditAsync(_otherScopeBuyer.Id, FinancialScope.BuyMoney, 500m, LedgerBalanceType.Regular, LedgerReferenceType.TopUp, Guid.NewGuid().ToString(), t4.AddMinutes(5));

        // 1. All TARHE_ELAHI transactions ordered DESC
        var all = await QueryAsync(new AdminLedgerTransactionsFilter(Page: 1, PageSize: 20));
        all.TotalCount.Should().Be(4);
        all.Items.Select(x => x.TransactionId).Should().Equal(tx4, tx3, tx2, tx1);
        all.Items.Should().NotContain(x => x.UserExternalId == _otherScopeBuyer.ExternalUserId);

        var purchaseItem = all.Items.Single(x => x.TransactionId == tx3);
        purchaseItem.UserExternalId.Should().Be(_buyerOne.ExternalUserId);
        purchaseItem.UserDisplayName.Should().Be("Sara Mohammadi");
        purchaseItem.Type.Should().Be("Purchase");
        purchaseItem.AmountNoor.Should().Be(-50m);
        purchaseItem.GiftAmountNoor.Should().Be(-30m);
        purchaseItem.OrderId.Should().Be($"cart:{cart.Id:D}");
        purchaseItem.TopUpId.Should().BeNull();
        purchaseItem.PaymentMethod.Should().BeNull();

        var gatewayItem = all.Items.Single(x => x.TransactionId == tx1);
        gatewayItem.TopUpId.Should().Be(gatewayTopUp.Id.Value);
        gatewayItem.PaymentMethod.Should().Be("Gateway");
        gatewayItem.OrderId.Should().BeNull();

        var cardItem = all.Items.Single(x => x.TransactionId == tx4);
        cardItem.UserDisplayName.Should().BeNull();
        cardItem.TopUpId.Should().Be(cardTopUp.Id.Value);
        cardItem.PaymentMethod.Should().Be("CardToCard");

        // 2. Filter by userExternalId
        var byUser = await QueryAsync(new AdminLedgerTransactionsFilter(UserExternalId: _buyerOne.ExternalUserId));
        byUser.TotalCount.Should().Be(3);
        byUser.Items.Select(x => x.TransactionId).Should().Equal(tx3, tx2, tx1);

        // 3. Filter by type and direction
        var credits = await QueryAsync(new AdminLedgerTransactionsFilter(Direction: "Credit"));
        credits.TotalCount.Should().Be(3);
        credits.Items.Should().OnlyContain(x => x.AmountNoor > 0m);

        var debits = await QueryAsync(new AdminLedgerTransactionsFilter(Direction: "Debit"));
        debits.TotalCount.Should().Be(1);
        debits.Items[0].TransactionId.Should().Be(tx3);

        var topUps = await QueryAsync(new AdminLedgerTransactionsFilter(Type: "TopUp"));
        topUps.TotalCount.Should().Be(2);
        topUps.Items.Select(x => x.TransactionId).Should().Equal(tx4, tx1);

        // 4. Filter by fromUtc (inclusive) and toUtc (exclusive)
        var ranged = await QueryAsync(new AdminLedgerTransactionsFilter(
            FromUtc: new DateTimeOffset(t2, TimeSpan.Zero),
            ToUtc: new DateTimeOffset(t4, TimeSpan.Zero)));
        ranged.TotalCount.Should().Be(2);
        ranged.Items.Select(x => x.TransactionId).Should().Equal(tx3, tx2);

        // 5. Pagination
        var page1 = await QueryAsync(new AdminLedgerTransactionsFilter(Page: 1, PageSize: 2));
        var page2 = await QueryAsync(new AdminLedgerTransactionsFilter(Page: 2, PageSize: 2));
        page1.TotalCount.Should().Be(4);
        page1.Items.Select(x => x.TransactionId).Should().Equal(tx4, tx3);
        page2.TotalCount.Should().Be(4);
        page2.Items.Select(x => x.TransactionId).Should().Equal(tx2, tx1);

        // 6. Unknown userExternalId & other-scope userExternalId return empty without creating user/wallet
        var unknownId = "unknown-user-" + Guid.NewGuid().ToString("N");
        var unknownResult = await QueryAsync(new AdminLedgerTransactionsFilter(UserExternalId: unknownId));
        unknownResult.TotalCount.Should().Be(0);
        unknownResult.Items.Should().BeEmpty();

        var otherScopeResult = await QueryAsync(new AdminLedgerTransactionsFilter(UserExternalId: _otherScopeBuyer.ExternalUserId));
        otherScopeResult.TotalCount.Should().Be(0);
        otherScopeResult.Items.Should().BeEmpty();

        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            (await db.Set<User>().AnyAsync(u => u.ExternalUserId == unknownId)).Should().BeFalse();
            (await db.Set<Wallet>().CountAsync()).Should().Be(3);
        }
    }

    [PostgresFact]
    public async Task HttpEndpoint_EnforcesAuthorizationValidationAndReturnsExpectedPayload()
    {
        var topUp = TopUpRequest.CreateGateway(_buyerOne.Id, 25m, 10000m, FinancialScope.TarheElahi);
        using (var scope = _provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            db.Add(topUp);
            await db.SaveChangesAsync();
        }

        await CreditAsync(
            _buyerOne.Id, FinancialScope.TarheElahi, 25m, LedgerBalanceType.Regular,
            LedgerReferenceType.TopUp, topUp.Id.ToString(), new DateTime(2026, 10, 11, 9, 0, 0, DateTimeKind.Utc));

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Host.UseDefaultServiceProvider(settings => settings.ValidateOnBuild = false);
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Strapi:JwtSecret"] = "admin-ledger-tests-only-secret-at-least-32-bytes",
            ["Strapi:JwtIssuer"] = "admin-ledger-tests-issuer",
            ["Strapi:JwtAudience"] = "admin-ledger-tests-audience"
        });
        builder.Services.AddPresentationServices(builder.Configuration);
        builder.Services.AddApplicationServices();
        builder.Services.AddInfrastructureServices(builder.Configuration);
        builder.Services.AddControllers().AddApplicationPart(typeof(AdminLedgerController).Assembly);
        builder.Services.AddSingleton(_dbOptions);
        builder.Services.AddScoped<ApplicationDbContext>();
        builder.Services.AddSingleton<IClaimsTransformation, TestClaimsTransformation>();
        builder.Services.AddAuthentication(authentication =>
        {
            authentication.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
            authentication.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
            authentication.DefaultForbidScheme = TestAuthenticationHandler.SchemeName;
        }).AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(TestAuthenticationHandler.SchemeName, _ => { });

        await using var app = builder.Build();
        app.UseMiddleware<GlobalExceptionHandlingMiddleware>();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapControllers();
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        try
        {
            // 401 Unauthenticated
            (await client.GetAsync("/api/admin/ledger/transactions")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

            // 403 Authenticated without Wallet.View
            client.DefaultRequestHeaders.Add("X-Test-User", _buyerOne.Id.Value.ToString());
            (await client.GetAsync("/api/admin/ledger/transactions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            client.DefaultRequestHeaders.Add("X-Test-Permission", Permissions.Purchases.View);
            (await client.GetAsync("/api/admin/ledger/transactions")).StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // 200 with Wallet.View
            client.DefaultRequestHeaders.Remove("X-Test-Permission");
            client.DefaultRequestHeaders.Add("X-Test-Permission", Permissions.Wallet.View);
            var ok = await client.GetAsync("/api/admin/ledger/transactions");
            ok.StatusCode.Should().Be(HttpStatusCode.OK);
            using var doc = JsonDocument.Parse(await ok.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("totalCount").GetInt32().Should().Be(1);
            var item = doc.RootElement.GetProperty("items")[0];
            item.GetProperty("userExternalId").GetString().Should().Be(_buyerOne.ExternalUserId);
            item.GetProperty("userDisplayName").GetString().Should().Be("Sara Mohammadi");
            item.GetProperty("type").GetString().Should().Be("TopUp");
            item.GetProperty("topUpId").GetGuid().Should().Be(topUp.Id.Value);
            item.GetProperty("paymentMethod").GetString().Should().Be("Gateway");

            // 400 Validation errors
            (await client.GetAsync("/api/admin/ledger/transactions?pageSize=0")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.GetAsync("/api/admin/ledger/transactions?pageSize=101")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.GetAsync("/api/admin/ledger/transactions?type=Unknown")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.GetAsync("/api/admin/ledger/transactions?direction=Sideways")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
            (await client.GetAsync("/api/admin/ledger/transactions?fromUtc=2026-10-12T00:00:00Z&toUtc=2026-10-12T00:00:00Z"))
                .StatusCode.Should().Be(HttpStatusCode.BadRequest);
        }
        finally
        {
            await app.StopAsync();
        }
    }

    private async Task<WalletTransactionPage<AdminLedgerTransactionItem>> QueryAsync(AdminLedgerTransactionsFilter filter)
    {
        using var scope = _provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISender>()
            .Send(new GetAdminLedgerTransactionsQuery(filter));
    }

    private async Task<Guid> CreditAsync(
        UserId userId,
        string scopeId,
        decimal amount,
        LedgerBalanceType balanceType,
        LedgerReferenceType referenceType,
        string? referenceId,
        DateTime createdAtUtc)
    {
        using var scope = _provider.CreateScope();
        var credit = scope.ServiceProvider.GetRequiredService<INoorCreditService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var result = await credit.CreditAsync(
            new NoorCreditRequest(scopeId, userId, amount, balanceType, referenceType, referenceId));
        await db.SaveChangesAsync();
        await db.Set<LedgerEntry>()
            .Where(e => e.TransactionId == result.TransactionId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAtUtc, createdAtUtc));
        return result.TransactionId;
    }

    private async Task<Guid> DebitPurchaseAsync(
        UserId userId,
        string scopeId,
        decimal amount,
        Guid cartId,
        DateTime createdAtUtc)
    {
        using var scope = _provider.CreateScope();
        var provisioning = scope.ServiceProvider.GetRequiredService<IUserWalletProvisioningService>();
        var posting = scope.ServiceProvider.GetRequiredService<IWalletPostingService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var wallet = await provisioning.GetOrCreateUserWalletAsync(userId, scopeId);
        var system = await provisioning.GetOrCreateSystemAccountAsync(scopeId);

        await posting.PostDebitAsync(
            wallet, system, amount, WalletDebitPurpose.Purchase, cartId,
            LedgerReferenceType.Purchase, cartId.ToString(), null, default);
        await db.SaveChangesAsync();
        await db.Set<LedgerEntry>()
            .Where(e => e.TransactionId == cartId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.CreatedAtUtc, createdAtUtc));
        return cartId;
    }

    private sealed class TestClaimsTransformation : IClaimsTransformation
    {
        public Task<ClaimsPrincipal> TransformAsync(ClaimsPrincipal principal) => Task.FromResult(principal);
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "AdminLedgerTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (!Guid.TryParse(Request.Headers["X-Test-User"], out var userId))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim> { new(AppClaimTypes.InternalUserId, userId.ToString()) };
            if (Request.Headers.TryGetValue("X-Test-Permission", out var permission))
            {
                claims.Add(new Claim(AppClaimTypes.Permission, permission.ToString()));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
            return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName)));
        }
    }
}
