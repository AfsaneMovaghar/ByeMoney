using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Identity.Roles;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;
using ByeMoney.Infrastructure.Modules.Purchases.Persistence;
using ByeMoney.Infrastructure.Modules.Purchases.Services;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed class ShippingRegionAndOriginPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "shipping_region_test_" + Guid.NewGuid().ToString("N");
    private string _adminConnection = null!;
    private DbContextOptions<ApplicationDbContext> _options = null!;

    public async Task InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("BYEMONEY_CART_PG_TESTS") != "1")
        {
            return;
        }

        _adminConnection = Environment.GetEnvironmentVariable("BYEMONEY_TEST_CONNECTION_STRING")
            ?? throw new InvalidOperationException("BYEMONEY_TEST_CONNECTION_STRING is required for PostgreSQL tests.");

        await using (var connection = new NpgsqlConnection(_adminConnection))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE SCHEMA \"{_schema}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(_adminConnection)
        {
            SearchPath = _schema,
            Pooling = false
        };

        _options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql(
                builder.ConnectionString,
                postgres => postgres.MigrationsHistoryTable("__EFMigrationsHistory", _schema))
            .Options;

        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        if (string.IsNullOrEmpty(_adminConnection))
        {
            return;
        }

        await using var connection = new NpgsqlConnection(_adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP SCHEMA IF EXISTS \"{_schema}\" CASCADE", connection);
        await command.ExecuteNonQueryAsync();
    }

    private ApplicationDbContext CreateDbContext() => new(_options);

    [CartPostgresFact]
    public async Task RevokingLastRegionNeverExpandsOperatorAccessAndReassignmentRestoresOnlyThatRegion()
    {
        await using var db = CreateDbContext();
        var user = User.CreateInitial("operator-" + Guid.NewGuid().ToString("N"));
        var unassigned = User.CreateInitial("unassigned-" + Guid.NewGuid().ToString("N"));
        var admin = User.CreateInitial("admin-" + Guid.NewGuid().ToString("N"));
        db.AddRange(user, unassigned, admin);
        await db.SaveChangesAsync();
        var adminRole = await db.Set<Role>().SingleAsync(r => r.Name == RoleNames.Admin);
        db.Add(UserRole.Create(admin.Id, adminRole.Id));
        await db.SaveChangesAsync();

        var store = new ShippingRegionOperatorStore(db);
        var adminAccess = new ShippingRegionAccessService(db, new RegionTestCurrentUser(admin.Id.Value));
        var assign = new AssignShippingRegionOperatorCommandHandler(store, adminAccess);
        var remove = new RemoveShippingRegionOperatorCommandHandler(store, adminAccess);
        var userAccess = new ShippingRegionAccessService(db, new RegionTestCurrentUser(user.Id.Value));
        var north = ShippingRegionConfiguration.NorthRegionId.Value;
        var east = ShippingRegionConfiguration.EastRegionId.Value;
        var ct = CancellationToken.None;

        (await assign.Handle(new(north, user.Id.Value), ct)).IsSuccess.Should().BeTrue();
        (await assign.Handle(new(east, user.Id.Value), ct)).IsSuccess.Should().BeTrue();
        (await userAccess.GetScopeAsync(ct)).AllowedRegionIds.Should().BeEquivalentTo(new[] { north, east });

        (await remove.Handle(new(north, user.Id.Value), ct)).IsSuccess.Should().BeTrue();
        (await userAccess.GetScopeAsync(ct)).AllowedRegionIds.Should().BeEquivalentTo(new[] { east });
        (await remove.Handle(new(east, user.Id.Value), ct)).IsSuccess.Should().BeTrue();
        var revoked = await userAccess.GetScopeAsync(ct);
        revoked.IsRestricted.Should().BeTrue();
        revoked.AllowedRegionIds.Should().BeEmpty();
        revoked.CanAccessRegion(north).Should().BeFalse();
        revoked.CanAccessRegion(null).Should().BeFalse();
        (await store.ListOperatorsAsync(new ShippingRegionId(east), FinancialScope.TarheElahi, ct)).Should().BeEmpty();

        (await assign.Handle(new(east, user.Id.Value), ct)).IsSuccess.Should().BeTrue();
        var restored = await userAccess.GetScopeAsync(ct);
        restored.IsRestricted.Should().BeTrue();
        restored.AllowedRegionIds.Should().BeEquivalentTo(new[] { east });
        (await db.Set<ShippingRegionOperator>().CountAsync(x => x.UserId == user.Id)).Should().Be(2);
        (await adminAccess.GetScopeAsync(ct)).IsRestricted.Should().BeFalse();
        (await new ShippingRegionAccessService(db, new RegionTestCurrentUser(unassigned.Id.Value)).GetScopeAsync(ct))
            .IsRestricted.Should().BeFalse();
    }

    private sealed class RegionTestCurrentUser(Guid userId) : ICurrentUserService
    {
        public Guid? UserId { get; } = userId;
    }

    [CartPostgresFact]
    public async Task RevocationMigrationPreservesExistingAssignmentAndRejectsUnsafeDowngrade()
    {
        const string previous = "20261229045434_AddShippingRegionOperators";
        await using var db = CreateDbContext();
        await db.GetService<IMigrator>().MigrateAsync(previous);
        var user = User.CreateInitial("existing-" + Guid.NewGuid().ToString("N"));
        db.Add(user);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ShippingRegionOperators" ("RegionId", "UserId", "SellerId", "AssignedAtUtc")
            VALUES ({ShippingRegionConfiguration.NorthRegionId.Value}, {user.Id.Value}, {FinancialScope.TarheElahi}, {DateTime.UtcNow})
            """);
        await db.Database.MigrateAsync();

        var assignment = await db.Set<ShippingRegionOperator>().SingleAsync(a => a.UserId == user.Id);
        assignment.IsActive.Should().BeTrue();
        assignment.Revoke();
        await db.SaveChangesAsync();
        await FluentActions.Awaiting(() => db.GetService<IMigrator>().MigrateAsync(previous))
            .Should().ThrowAsync<PostgresException>();
    }

    [CartPostgresFact]
    public async Task MigrationSeedsFourRegionsForCurrentStoreIdempotently()
    {
        await using var db = CreateDbContext();
        await db.Database.MigrateAsync();

        var regions = await db.Set<ShippingRegion>()
            .AsNoTracking()
            .OrderBy(r => r.Code)
            .ToListAsync();

        regions.Should().HaveCount(4);
        regions.Select(r => (r.Id, r.SellerId, r.Code, r.DisplayName, r.IsActive))
            .Should().BeEquivalentTo(
            [
                (ShippingRegionConfiguration.NorthRegionId, FinancialScope.TarheElahi, "north", "شمال", true),
                (ShippingRegionConfiguration.SouthRegionId, FinancialScope.TarheElahi, "south", "جنوب", true),
                (ShippingRegionConfiguration.EastRegionId, FinancialScope.TarheElahi, "east", "شرق", true),
                (ShippingRegionConfiguration.WestRegionId, FinancialScope.TarheElahi, "west", "غرب", true)
            ]);
    }

    [CartPostgresFact]
    public async Task PersistsMultipleOriginsSenderProfileAndAllowsFutureSellerWithoutRegion()
    {
        var sender = ShippingSenderProfile.Create(
            firstName: "علی",
            lastName: "رضایی",
            mobileNo: "09123456789",
            telephoneNo: "01155223344",
            address: "رامسر، خیابان شهید مطهری، پلاک ۱۰",
            cityId: 573,
            cityName: "رامسر",
            companyName: "شرکت خاک تا افلاک",
            nationalCode: "0012345678",
            postCode: "4691712345",
            lat: 36.9169,
            lon: 50.6584);

        await using (var db = CreateDbContext())
        {
            var north = await db.Set<ShippingRegion>()
                .SingleAsync(r => r.Id == ShippingRegionConfiguration.NorthRegionId);
            var east = await db.Set<ShippingRegion>()
                .SingleAsync(r => r.Id == ShippingRegionConfiguration.EastRegionId);

            var ramsar = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "ramsar",
                FinancialScope.TarheElahi,
                "رامسر",
                north,
                sender);
            var rasht = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "rasht",
                FinancialScope.TarheElahi,
                "رشت",
                north);
            var futureOrigin = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "bm-central",
                FinancialScope.BuyMoney,
                "انبار بای‌مانی",
                region: null);
            var futureRegion = ShippingRegion.Create(
                ShippingRegionId.New(),
                FinancialScope.BuyMoney,
                "north",
                "شمال بای‌مانی");

            db.AddRange(ramsar, rasht, futureOrigin, futureRegion);
            await db.SaveChangesAsync();

            ramsar.UpdateDisplayName("انبار رامسر");
            ramsar.AssignRegion(east);
            await db.SaveChangesAsync();
        }

        await using (var verify = CreateDbContext())
        {
            var reloadedRamsar = await verify.Set<ShippingOrigin>()
                .AsNoTracking()
                .SingleAsync(o => o.OriginId == "ramsar");
            reloadedRamsar.DisplayName.Should().Be("انبار رامسر");
            reloadedRamsar.RegionId.Should().Be(ShippingRegionConfiguration.EastRegionId);
            reloadedRamsar.SenderProfile.Should().Be(sender);

            var reloadedRasht = await verify.Set<ShippingOrigin>()
                .AsNoTracking()
                .SingleAsync(o => o.OriginId == "rasht");
            reloadedRasht.RegionId.Should().Be(ShippingRegionConfiguration.NorthRegionId);
            reloadedRasht.SenderProfile.Should().BeNull();

            var reloadedFuture = await verify.Set<ShippingOrigin>()
                .AsNoTracking()
                .SingleAsync(o => o.OriginId == "bm-central");
            reloadedFuture.RegionId.Should().BeNull();
            reloadedFuture.SellerId.Should().Be(FinancialScope.BuyMoney);
        }
    }

    [CartPostgresFact]
    public async Task DatabaseEnforcesOwnershipRequiredRegionUniquenessFormatAndDeleteRestrict()
    {
        await using var db = CreateDbContext();
        var northId = ShippingRegionConfiguration.NorthRegionId.Value;

        var futureRegion = ShippingRegion.Create(
            ShippingRegionId.New(),
            FinancialScope.BuyMoney,
            "central",
            "مرکز");
        db.Add(futureRegion);
        await db.SaveChangesAsync();

        // TARHE_ELAHI without region
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'missing-region', 'TARHE_ELAHI', 'بی‌منطقه', NULL, FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_TarheElahiRegionRequired");

        // Cross-owner region assignment
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'cross-owner', 'TARHE_ELAHI', 'تداخل مالک', {futureRegion.Id.Value}, FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_ShippingOrigins_ShippingRegions_RegionId_SellerId");

        // Active origin without sender is rejected even through direct persistence.
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'active-without-sender', 'TARHE_ELAHI', 'Invalid', {northId}, TRUE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_ActiveSender");

        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId",
                    "SenderFirstName", "SenderLastName", "SenderMobileNo", "SenderTelephoneNo",
                    "SenderAddress", "SenderCityId", "SenderCityName", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'sample-sender', 'TARHE_ELAHI', 'Invalid', {northId},
                    'First', 'Last', '09120000000', '02112345678',
                    'Complete address', 573, 'Ramsar', TRUE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_ActiveSender");

        // Valid origin then duplicate OriginId
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
            VALUES ({Guid.NewGuid()}, 'ramsar', 'TARHE_ELAHI', 'رامسر', {northId}, FALSE, {DateTime.UtcNow})
            """);

        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'ramsar', 'BUYMONEY', 'رامسر تکراری', NULL, FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.UniqueViolation,
            "IX_ShippingOrigins_OriginId");

        // Duplicate (SellerId, Code) on ShippingRegions
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingRegions" ("Id", "SellerId", "Code", "DisplayName", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'TARHE_ELAHI', 'north', 'شمال تکراری', FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.UniqueViolation,
            "IX_ShippingRegions_SellerId_Code");

        // Invalid slug formats
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingRegions" ("Id", "SellerId", "Code", "DisplayName", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'BUYMONEY', 'Invalid_Code', 'نامعتبر', FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingRegions_Code_Format");

        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'Invalid_Origin', 'BUYMONEY', 'نامعتبر', NULL, FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_OriginId_Format");

        // Invalid SellerId
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingRegions" ("Id", "SellerId", "Code", "DisplayName", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'UNKNOWN', 'custom', 'نامعتبر', FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingRegions_SellerId");

        // Blank DisplayName
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'blank-name', 'BUYMONEY', '   ', NULL, FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_DisplayName_NotBlank");

        // Partial SenderProfile (only FirstName)
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "SenderFirstName", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'partial-sender', 'BUYMONEY', 'ناقص', NULL, 'علی', FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_SenderProfile");

        // SenderProfile with only Lat
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOrigins" ("Id", "OriginId", "SellerId", "DisplayName", "RegionId",
                    "SenderFirstName", "SenderLastName", "SenderMobileNo", "SenderTelephoneNo",
                    "SenderAddress", "SenderCityId", "SenderCityName", "SenderLat", "IsActive", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'partial-coords', 'BUYMONEY', 'مختصات ناقص', NULL,
                    'علی', 'رضایی', '09123456789', '01155223344',
                    'نشانی کامل', 573, 'رامسر', 36.9, FALSE, {DateTime.UtcNow})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOrigins_SenderProfile");

        // Deleting a referenced region is blocked
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM \"ShippingRegions\" WHERE \"Id\" = {northId}"),
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_ShippingOrigins_ShippingRegions_RegionId_SellerId");
    }

    [CartPostgresFact]
    public async Task MigrationRoundTripsDownAndUp()
    {
        await using var db = CreateDbContext();
        var migrator = db.GetService<IMigrator>();

        await migrator.MigrateAsync("20261219102805_AddCheckoutBatches");
        var tablesAfterDown = await db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value"
            FROM information_schema.tables
            WHERE table_schema = {_schema}
              AND table_name IN ('ShippingRegions', 'ShippingOrigins')
            """).SingleAsync();
        tablesAfterDown.Should().Be(0);

        await migrator.MigrateAsync();
        var countAfterUp = await db.Set<ShippingRegion>().CountAsync();
        countAfterUp.Should().Be(4);
    }

    private static async Task AssertConstraintAsync(Func<Task> action, string expectedSqlState, string expectedConstraint)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        ex.SqlState.Should().Be(expectedSqlState);
        ex.ConstraintName.Should().Be(expectedConstraint);
    }
}
