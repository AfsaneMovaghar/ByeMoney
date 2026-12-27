using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Modules.Purchases.Persistence;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed class GeographyPostgresTests : IAsyncLifetime
{
    private const string PreviousMigrationId = "20261221065545_AddShippingOriginSettings";

    private readonly string _schema = "geography_test_" + Guid.NewGuid().ToString("N");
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
    public async Task PersistsEmptyTablesByDefault_AllowsDuplicateNamesAndSamePostexCodeAcrossTypes_AndPreservesIdsOnRename()
    {
        ProvinceId provinceAId;
        ProvinceId provinceBId;
        CityId cityAId;
        CityId cityBId;

        await using (var db = CreateDbContext())
        {
            (await db.Set<Province>().CountAsync()).Should().Be(0);
            (await db.Set<City>().CountAsync()).Should().Be(0);

            // Same PostexCode (1) is allowed across different entity types (Province vs City).
            var provinceA = Province.Create(ProvinceId.New(), "استان آزمایشی", 1);
            var provinceB = Province.Create(ProvinceId.New(), "استان آزمایشی", 2);
            provinceAId = provinceA.Id;
            provinceBId = provinceB.Id;

            // Same city name across different provinces is allowed.
            var cityA = City.Create(CityId.New(), provinceAId, "شهر مشترک", 1);
            var cityB = City.Create(CityId.New(), provinceBId, "شهر مشترک", 2);
            cityAId = cityA.Id;
            cityBId = cityB.Id;

            db.AddRange(provinceA, provinceB, cityA, cityB);
            await db.SaveChangesAsync();

            provinceA.UpdateName("استان آزمایشی جدید");
            cityA.UpdateName("شهر مشترک جدید");
            await db.SaveChangesAsync();
        }

        await using (var verify = CreateDbContext())
        {
            var reloadedProvinceA = await verify.Set<Province>().AsNoTracking().SingleAsync(p => p.Id == provinceAId);
            reloadedProvinceA.Name.Should().Be("استان آزمایشی جدید");
            reloadedProvinceA.PostexCode.Should().Be(1);
            reloadedProvinceA.UpdatedAt.Should().NotBeNull();

            var reloadedCityA = await verify.Set<City>().AsNoTracking().SingleAsync(c => c.Id == cityAId);
            reloadedCityA.Name.Should().Be("شهر مشترک جدید");
            reloadedCityA.ProvinceId.Should().Be(provinceAId);
            reloadedCityA.PostexCode.Should().Be(1);
            reloadedCityA.UpdatedAt.Should().NotBeNull();

            var reloadedCityB = await verify.Set<City>().AsNoTracking().SingleAsync(c => c.Id == cityBId);
            reloadedCityB.Name.Should().Be("شهر مشترک");
            reloadedCityB.ProvinceId.Should().Be(provinceBId);
            reloadedCityB.PostexCode.Should().Be(2);
            reloadedCityB.UpdatedAt.Should().BeNull();
        }
    }

    [CartPostgresFact]
    public async Task DatabaseEnforcesCheckConstraintsUniquePostexCodeAndRestrictDelete()
    {
        await using var db = CreateDbContext();
        var province = Province.Create(ProvinceId.New(), "مازندران", 27);
        var city = City.Create(CityId.New(), province.Id, "رامسر", 573);
        db.AddRange(province, city);
        await db.SaveChangesAsync();

        var now = DateTime.UtcNow;

        // Duplicate Province PostexCode
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Provinces" ("Id", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'تکراری', 27, {now})
                """),
            PostgresErrorCodes.UniqueViolation,
            "IX_Provinces_PostexCode");

        // Blank Province Name
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Provinces" ("Id", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, '   ', 28, {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_Provinces_Name_NotBlank");

        // Non-positive Province PostexCode
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Provinces" ("Id", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, 'نامعتبر', 0, {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_Provinces_PostexCode_Positive");

        // Duplicate City PostexCode
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Cities" ("Id", "ProvinceId", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, {province.Id.Value}, 'شهر تکراری', 573, {now})
                """),
            PostgresErrorCodes.UniqueViolation,
            "IX_Cities_PostexCode");

        // Non-existent ProvinceId on City
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Cities" ("Id", "ProvinceId", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, {Guid.NewGuid()}, 'شهر بی‌استان', 999, {now})
                """),
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_Cities_Provinces_ProvinceId");

        // Blank City Name
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Cities" ("Id", "ProvinceId", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, {province.Id.Value}, '  ', 998, {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_Cities_Name_NotBlank");

        // Non-positive City PostexCode
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "Cities" ("Id", "ProvinceId", "Name", "PostexCode", "CreatedAtUtc")
                VALUES ({Guid.NewGuid()}, {province.Id.Value}, 'کد صفر', 0, {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_Cities_PostexCode_Positive");

        // Deleting a Province with Cities is blocked by Restrict
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM \"Provinces\" WHERE \"Id\" = {province.Id.Value}"),
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_Cities_Provinces_ProvinceId");
    }

    [CartPostgresFact]
    public async Task MigrationUpAndDownPreserveExistingShippingTablesAndWorkOverPopulatedTables()
    {
        await using var db = CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        var originId = ShippingOriginId.New();

        await migrator.MigrateAsync(PreviousMigrationId);

        (await TableExistsAsync(db, "Provinces")).Should().BeFalse();
        (await TableExistsAsync(db, "Cities")).Should().BeFalse();

        var north = await db.Set<ShippingRegion>()
            .SingleAsync(r => r.Id == ShippingRegionConfiguration.NorthRegionId);
        var origin = ShippingOrigin.Create(
            originId,
            "geo-migration-origin",
            FinancialScope.TarheElahi,
            "مبدأ پیش از مهاجرت جغرافیا",
            north);
        db.Add(origin);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        // Apply Up over populated ShippingOrigins / ShippingRegions.
        await migrator.MigrateAsync();

        (await TableExistsAsync(db, "Provinces")).Should().BeTrue();
        (await TableExistsAsync(db, "Cities")).Should().BeTrue();
        (await db.Set<Province>().CountAsync()).Should().Be(0);
        (await db.Set<City>().CountAsync()).Should().Be(0);

        var preservedOrigin = await db.Set<ShippingOrigin>()
            .AsNoTracking()
            .SingleAsync(o => o.Id == originId);
        preservedOrigin.OriginId.Should().Be("geo-migration-origin");
        preservedOrigin.RegionId.Should().Be(ShippingRegionConfiguration.NorthRegionId);

        // Populate Provinces and Cities, then verify Down runs cleanly without touching existing tables.
        var province = Province.Create(ProvinceId.New(), "گیلان", 25);
        var city = City.Create(CityId.New(), province.Id, "رشت", 401);
        db.AddRange(province, city);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync(PreviousMigrationId);

        (await TableExistsAsync(db, "Provinces")).Should().BeFalse();
        (await TableExistsAsync(db, "Cities")).Should().BeFalse();

        var preservedAfterDownOriginId = await db.Database
            .SqlQueryRaw<string>(
                """SELECT "OriginId" AS "Value" FROM "ShippingOrigins" WHERE "Id" = {0}""",
                originId.Value)
            .SingleAsync();
        preservedAfterDownOriginId.Should().Be("geo-migration-origin");

        // Re-apply Up cleanly.
        await migrator.MigrateAsync();
        (await TableExistsAsync(db, "Provinces")).Should().BeTrue();
        (await TableExistsAsync(db, "Cities")).Should().BeTrue();

        var preservedAfterUp = await db.Set<ShippingOrigin>()
            .AsNoTracking()
            .SingleAsync(o => o.Id == originId);
        preservedAfterUp.OriginId.Should().Be("geo-migration-origin");
    }

    private async Task<bool> TableExistsAsync(ApplicationDbContext db, string tableName)
    {
        var count = await db.Database.SqlQuery<int>(
            $"""
            SELECT count(*)::int AS "Value"
            FROM information_schema.tables
            WHERE table_schema = {_schema}
              AND table_name = {tableName}
            """).SingleAsync();
        return count == 1;
    }

    private static async Task AssertConstraintAsync(Func<Task> action, string expectedSqlState, string expectedConstraint)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        ex.SqlState.Should().Be(expectedSqlState);
        ex.ConstraintName.Should().Be(expectedConstraint);
    }
}
