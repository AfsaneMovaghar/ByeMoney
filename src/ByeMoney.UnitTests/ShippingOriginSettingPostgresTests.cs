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

public sealed class ShippingOriginSettingPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "shipping_origin_setting_test_" + Guid.NewGuid().ToString("N");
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
    public async Task PersistsIndependentSettingsPerOriginInSameRegionAndSurvivesRegionChange()
    {
        var sender = CreateValidSender();
        ShippingOriginId originAId;
        ShippingOriginId originBId;
        ShippingOriginId originWithoutSettingId;

        await using (var db = CreateDbContext())
        {
            var north = await db.Set<ShippingRegion>()
                .SingleAsync(r => r.Id == ShippingRegionConfiguration.NorthRegionId);
            var east = await db.Set<ShippingRegion>()
                .SingleAsync(r => r.Id == ShippingRegionConfiguration.EastRegionId);

            var originA = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "ramsar",
                FinancialScope.TarheElahi,
                "رامسر",
                north,
                CreateValidSender(),
                isActive: true);
            var originB = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "rasht",
                FinancialScope.TarheElahi,
                "رشت",
                north,
                CreateValidSender(),
                isActive: true);
            var originWithoutSetting = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "sari",
                FinancialScope.TarheElahi,
                "ساری",
                north);

            originAId = originA.Id;
            originBId = originB.Id;
            originWithoutSettingId = originWithoutSetting.Id;

            var settingA = ShippingOriginSetting.Create(
                originAId,
                ShippingCostMode.Fixed,
                150_000m,
                ShippingPackagingMode.Manual,
                ShippingCollectionType.CourierDropOff,
                "IR_POST",
                "EXPRESS",
                freeShippingThresholdInNoor: 0m,
                packagingAmountInNoor: 20_000m);

            var settingB = ShippingOriginSetting.Create(
                originBId,
                ShippingCostMode.Postex,
                null,
                ShippingPackagingMode.Postex,
                ShippingCollectionType.PostexDropOff,
                "CHAPAR",
                "CHAPAR",
                freeShippingThresholdInNoor: 800_000m,
                packagingAmountInNoor: 0m);

            db.AddRange(originA, originB, originWithoutSetting, settingA, settingB);
            await db.SaveChangesAsync();

            originA.AssignRegion(east);
            await db.SaveChangesAsync();
        }

        await using (var verify = CreateDbContext())
        {
            var reloadedA = await verify.Set<ShippingOrigin>().AsNoTracking().SingleAsync(o => o.Id == originAId);
            reloadedA.RegionId.Should().Be(ShippingRegionConfiguration.EastRegionId);
            reloadedA.SenderProfile.Should().Be(sender);

            var reloadedSettingA = await verify.Set<ShippingOriginSetting>().AsNoTracking().SingleAsync(s => s.Id == originAId);
            reloadedSettingA.CostMode.Should().Be(ShippingCostMode.Fixed);
            reloadedSettingA.FixedAmountInNoor.Should().Be(150_000m);
            reloadedSettingA.FreeShippingThresholdInNoor.Should().Be(0m);
            reloadedSettingA.PackagingMode.Should().Be(ShippingPackagingMode.Manual);
            reloadedSettingA.PackagingAmountInNoor.Should().Be(20_000m);
            reloadedSettingA.CollectionType.Should().Be(ShippingCollectionType.CourierDropOff);
            reloadedSettingA.CourierCode.Should().Be("IR_POST");
            reloadedSettingA.ServiceType.Should().Be("EXPRESS");

            var reloadedSettingB = await verify.Set<ShippingOriginSetting>().AsNoTracking().SingleAsync(s => s.Id == originBId);
            reloadedSettingB.CostMode.Should().Be(ShippingCostMode.Postex);
            reloadedSettingB.FixedAmountInNoor.Should().BeNull();
            reloadedSettingB.FreeShippingThresholdInNoor.Should().Be(800_000m);
            reloadedSettingB.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
            reloadedSettingB.PackagingAmountInNoor.Should().Be(0m);
            reloadedSettingB.CollectionType.Should().Be(ShippingCollectionType.PostexDropOff);
            reloadedSettingB.CourierCode.Should().Be("CHAPAR");
            reloadedSettingB.ServiceType.Should().Be("CHAPAR");

            var missingSetting = await verify.Set<ShippingOriginSetting>().AsNoTracking().SingleOrDefaultAsync(s => s.Id == originWithoutSettingId);
            missingSetting.Should().BeNull();

            var storedStrings = await verify.Database.SqlQuery<string>(
                $"""
                SELECT "CostMode" || '|' || "PackagingMode" || '|' || "CollectionType" AS "Value"
                FROM "ShippingOriginSettings"
                WHERE "ShippingOriginId" = {originBId.Value}
                """).SingleAsync();
            storedStrings.Should().Be("Postex|Postex|postex_drop_off");
        }
    }

    [CartPostgresFact]
    public async Task DatabaseEnforcesKeysRestrictAndAllCheckConstraints()
    {
        await using var db = CreateDbContext();
        var north = await db.Set<ShippingRegion>()
            .SingleAsync(r => r.Id == ShippingRegionConfiguration.NorthRegionId);
        var origin = ShippingOrigin.Create(
            ShippingOriginId.New(),
            "constraint-origin",
            FinancialScope.TarheElahi,
            "مبدأ آزمون",
            north);
        db.Add(origin);
        await db.SaveChangesAsync();

        var originId = origin.Id.Value;
        var missingOriginId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        // Setting for non-existent origin
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({missingOriginId}, 'Postex', NULL, NULL, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_ShippingOriginSettings_ShippingOrigins_ShippingOriginId");

        // Invalid CostMode
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Invalid', 0, NULL, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_CostMode");

        // Invalid PackagingMode
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, NULL, 'Invalid', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_PackagingMode");

        // Invalid CollectionType
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, NULL, 'Manual', 0, 'invalid_mode', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_CollectionType");

        // Fixed mode with NULL FixedAmountInNoor
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Fixed', NULL, NULL, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_FixedModeRequiresAmount");

        // Negative amounts
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Fixed', -1, NULL, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_FixedAmount");

        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, -1, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_FreeThreshold");

        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, NULL, 'Manual', -1, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_PackagingAmount");

        // Numeric(18,0) overflow
        var overflowEx = await Assert.ThrowsAsync<PostgresException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "ShippingOriginSettings"
                ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                 "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
            VALUES ({originId}, 'Fixed', 1000000000000000000, NULL, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'EXPRESS', {now})
            """));
        overflowEx.SqlState.Should().Be(PostgresErrorCodes.NumericValueOutOfRange);

        // Invalid CourierCode and ServiceType
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, NULL, 'Manual', 0, 'courier_drop_off', 'ir_post', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_CourierCode");

        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, NULL, 'Manual', 0, 'courier_drop_off', 'IR_POST', 'BAD-SERVICE', {now})
                """),
            PostgresErrorCodes.CheckViolation,
            "CK_ShippingOriginSettings_ServiceType");

        // Valid insert using DB default for PackagingAmountInNoor and Fixed + Postex packaging combination
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "ShippingOriginSettings"
                ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                 "PackagingMode", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
            VALUES ({originId}, 'Fixed', 0, NULL, 'Postex', 'postex_drop_off', 'IR_POST', 'EXPRESS', {now})
            """);

        var defaultPackaging = await db.Database.SqlQuery<decimal>(
            $"""
            SELECT "PackagingAmountInNoor" AS "Value"
            FROM "ShippingOriginSettings"
            WHERE "ShippingOriginId" = {originId}
            """).SingleAsync();
        defaultPackaging.Should().Be(0m);

        // Duplicate settings row for the same origin
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"""
                INSERT INTO "ShippingOriginSettings"
                    ("ShippingOriginId", "CostMode", "FixedAmountInNoor", "FreeShippingThresholdInNoor",
                     "PackagingMode", "PackagingAmountInNoor", "CollectionType", "CourierCode", "ServiceType", "CreatedAtUtc")
                VALUES ({originId}, 'Postex', NULL, NULL, 'Manual', 0, 'pick_up', 'IR_POST', 'EXPRESS', {now})
                """),
            PostgresErrorCodes.UniqueViolation,
            "PK_ShippingOriginSettings");

        // Deleting referenced origin is blocked by Restrict
        await AssertConstraintAsync(
            () => db.Database.ExecuteSqlInterpolatedAsync(
                $"DELETE FROM \"ShippingOrigins\" WHERE \"Id\" = {originId}"),
            PostgresErrorCodes.ForeignKeyViolation,
            "FK_ShippingOriginSettings_ShippingOrigins_ShippingOriginId");
    }

    [CartPostgresFact]
    public async Task MigrationUpAndDownPreserveExistingOriginsAndSenderProfiles()
    {
        await using var db = CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        var sender = CreateValidSender();
        var originId = ShippingOriginId.New();

        // Roll back to pre-settings migration first.
        await migrator.MigrateAsync("20261220110757_EnforceActiveShippingOriginSender");

        // مدل فعلی ستون‌های مهاجرت‌های بعدی را دارد؛ دادهٔ تاریخی با شِمای همان نسخه درج می‌شود.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO "ShippingOrigins"
                ("Id", "OriginId", "SellerId", "DisplayName", "RegionId", "IsActive", "CreatedAtUtc",
                 "SenderFirstName", "SenderLastName", "SenderMobileNo", "SenderTelephoneNo",
                 "SenderAddress", "SenderCityId", "SenderCityName", "SenderCompanyName",
                 "SenderNationalCode", "SenderPostCode", "SenderLat", "SenderLon")
            VALUES ({originId.Value}, 'pre-migration-origin', {FinancialScope.TarheElahi}, 'مبدأ پیش از مهاجرت',
                    {ShippingRegionConfiguration.NorthRegionId.Value}, true, {DateTime.UtcNow},
                    {sender.FirstName}, {sender.LastName}, {sender.MobileNo}, {sender.TelephoneNo},
                    {sender.Address}, {sender.CityId}, {sender.CityName}, {sender.CompanyName},
                    {sender.NationalCode}, {sender.PostCode}, {sender.Lat}, {sender.Lon})
            """);

        // Apply AddShippingOriginSettings over populated ShippingOrigins table.
        await migrator.MigrateAsync();

        var tableExistsAfterUp = await TableExistsAsync(db, "ShippingOriginSettings");
        tableExistsAfterUp.Should().BeTrue();

        var preservedAfterUp = await db.Set<ShippingOrigin>()
            .AsNoTracking()
            .SingleAsync(o => o.Id == originId);
        preservedAfterUp.OriginId.Should().Be("pre-migration-origin");
        preservedAfterUp.RegionId.Should().Be(ShippingRegionConfiguration.NorthRegionId);
        preservedAfterUp.IsActive.Should().BeTrue();
        preservedAfterUp.SenderProfile.Should().Be(sender);

        // No fake seed/backfill rows should be created automatically.
        var settingsCount = await db.Set<ShippingOriginSetting>().CountAsync();
        settingsCount.Should().Be(0);

        // Add settings row, then roll back migration Down over populated settings table.
        db.Add(ShippingOriginSetting.Create(
            originId,
            ShippingCostMode.Fixed,
            250_000m,
            ShippingPackagingMode.Manual,
            ShippingCollectionType.CourierDropOff,
            "IR_POST",
            "EXPRESS"));
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await migrator.MigrateAsync("20261220110757_EnforceActiveShippingOriginSender");

        var tableExistsAfterDown = await TableExistsAsync(db, "ShippingOriginSettings");
        tableExistsAfterDown.Should().BeFalse();

        // مدل فعلی فقط پس از بازگرداندن شِمای کامل قابل استفاده است.
        await migrator.MigrateAsync();
        (await TableExistsAsync(db, "ShippingOriginSettings")).Should().BeTrue();
        var preservedAfterDown = await db.Set<ShippingOrigin>()
            .AsNoTracking()
            .SingleAsync(o => o.Id == originId);
        preservedAfterDown.OriginId.Should().Be("pre-migration-origin");
        preservedAfterDown.SenderProfile.Should().Be(sender);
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

    private static ShippingSenderProfile CreateValidSender() =>
        ShippingSenderProfile.Create(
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

    private static async Task AssertConstraintAsync(Func<Task> action, string expectedSqlState, string expectedConstraint)
    {
        var ex = await Assert.ThrowsAsync<PostgresException>(action);
        ex.SqlState.Should().Be(expectedSqlState);
        ex.ConstraintName.Should().Be(expectedConstraint);
    }
}
