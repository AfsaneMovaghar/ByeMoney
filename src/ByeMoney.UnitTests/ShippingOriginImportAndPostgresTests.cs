using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Modules.Geography.Persistence;
using ByeMoney.Infrastructure.Modules.Purchases.Persistence;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed class ShippingOriginImportAndPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "shipping_origin_api_test_" + Guid.NewGuid().ToString("N");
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

    private static IPostexLegacyOriginReader CreateTestLegacyPostexReader()
    {
        var data = new Dictionary<string, LegacyPostexSenderData>(StringComparer.OrdinalIgnoreCase)
        {
            ["ramsar"] = new(
                FirstName: "تست",
                LastName: "رامسر",
                MobileNo: "09111112233",
                TelephoneNo: "01155220000",
                CompanyName: "شرکت آزمایشی",
                NationalCode: null,
                Address: "رامسر، خیابان آزمایشی، پلاک ۱۰",
                CityId: 573,
                CityName: "رامسر",
                PostCode: null,
                Lat: null,
                Lon: null),
            ["mashhad"] = new(
                FirstName: "تست",
                LastName: "مشهد",
                MobileNo: "09151112233",
                TelephoneNo: "05133220000",
                CompanyName: "شرکت آزمایشی",
                NationalCode: null,
                Address: "مشهد، خیابان آزمایشی، پلاک ۲۰",
                CityId: 259,
                CityName: "مشهد",
                PostCode: null,
                Lat: null,
                Lon: null),
            ["tabriz"] = new(
                FirstName: "خاک",
                LastName: "تا افلاک",
                MobileNo: "09120000000",
                TelephoneNo: "02100000000",
                CompanyName: "شرکت خاک تا افلاک",
                NationalCode: null,
                Address: "تبریز",
                CityId: 74,
                CityName: "تبریز",
                PostCode: null,
                Lat: null,
                Lon: null),
            ["tehran"] = new(
                FirstName: "تست",
                LastName: "تهران",
                MobileNo: "09121112233",
                TelephoneNo: "02122334455",
                CompanyName: "شرکت آزمایشی",
                NationalCode: null,
                Address: "تهران، خیابان آزمایشی، پلاک ۳۰",
                CityId: 1,
                CityName: "تهران",
                PostCode: null,
                Lat: null,
                Lon: null)
        };

        var mock = new Mock<IPostexLegacyOriginReader>();
        mock.Setup(r => r.ReadConfiguredOrigins()).Returns(data);
        return mock.Object;
    }

    [CartPostgresFact]
    public async Task DryRunApplyRerunAndAdminEditsAreIdempotentAndNeverGuessRegion()
    {
        var postexReader = CreateTestLegacyPostexReader();

        var sourceItems = new ImportShippingOriginSourceItem[]
        {
            new("ramsar", "شمال", 573, "رامسر", null, null),
            new("mashhad", "شرق", 259, "مشهد", null, null),
            new("tabriz", "غرب", 74, "تبریز", null, null),
            new("bejestan", "شرق", 294, "بجستان", null, null),
            // Duplicate origin in source input
            new("dup-origin", "تکراری یک", 573, "رامسر", "north", null),
            new("dup-origin", "تکراری دو", 573, "رامسر", "north", null),
            // Missing explicit region mapping (even though displayName says "شمال" and city is "رامسر"!)
            new("unmapped-origin", "شمال", 573, "رامسر", null, null),
            // Duplicate region mapping
            new("dup-map-origin", "غرب", 74, "تبریز", null, null),
            // City mismatch between source and sender
            new("city-mismatch", "جنوب", 999, "شیراز", "south",
                new LegacyPostexSenderData("علی", "تستی", "09171112233", "07133220000", null, null, "شیراز، خیابان تستی ۱", 1, "تهران", null, null, null))
        };

        var regionMappings = new ImportOriginRegionMapping[]
        {
            new("ramsar", "north"),
            new("mashhad", "east"),
            new("tabriz", "west"),
            new("bejestan", "east"),
            new("dup-map-origin", "west"),
            new("dup-map-origin", "south")
        };

        // 0. Seed geography reference for Ramsar and Mashhad
        var mazandaranId = ProvinceId.New();
        var ramsarCityId = CityId.New();
        await using (var db = CreateDbContext())
        {
            var mazandaran = Province.Create(mazandaranId, "مازندران", 21);
            var ramsarCity = City.Create(ramsarCityId, mazandaranId, "رامسر", 573);
            db.AddRange(mazandaran, ramsarCity);
            await db.SaveChangesAsync();
        }

        // 1. Dry-run writes nothing
        await using (var db = CreateDbContext())
        {
            var service = new ShippingOriginImportService(new ShippingOriginStore(db), postexReader, new GeographyStore(db));
            var dryReportResult = await service.ImportAsync(true, sourceItems, regionMappings, true, CancellationToken.None);
            dryReportResult.IsSuccess.Should().BeTrue();
            var dryReport = dryReportResult.Value;

            dryReport.DryRun.Should().BeTrue();
            dryReport.CreatedCompleteCount.Should().Be(2); // ramsar, mashhad
            dryReport.CreatedIncompleteCount.Should().Be(3); // tabriz (sample), bejestan (missing sender), city-mismatch
            dryReport.SkippedInvalidCount.Should().Be(4); // 2x dup-origin, unmapped-origin, dup-map-origin
            dryReport.UnmatchedPostexSenderCount.Should().Be(1); // tehran
            dryReport.UnmatchedPostexSenders.Single().OriginId.Should().Be("tehran");

            (await db.Set<ShippingOrigin>().CountAsync()).Should().Be(0);

            dryReport.Items.Single(i => i.OriginId == "unmapped-origin")
                .Issues.Should().Contain(issue => issue.Code == ShippingOriginImportIssueCodes.MissingRegionMapping);
            dryReport.Items.Single(i => i.OriginId == "tabriz")
                .Issues.Should().Contain(issue => issue.Code == ShippingOriginImportIssueCodes.SampleSenderProfile);
            dryReport.Items.Single(i => i.OriginId == "bejestan")
                .Issues.Should().Contain(issue => issue.Code == ShippingOriginImportIssueCodes.MissingSenderProfile);
            dryReport.Items.Single(i => i.OriginId == "city-mismatch")
                .Issues.Should().Contain(issue => issue.Code == ShippingOriginImportIssueCodes.SenderCityMismatch);
            dryReport.Items.Single(i => i.OriginId == "dup-map-origin")
                .Issues.Should().Contain(issue => issue.Code == ShippingOriginImportIssueCodes.DuplicateRegionMapping);
            dryReport.Items.Where(i => i.OriginId == "dup-origin")
                .Should().OnlyContain(i =>
                    i.Action == ShippingOriginImportActions.SkippedInvalid &&
                    i.Issues.Any(issue => issue.Code == ShippingOriginImportIssueCodes.DuplicateOriginId));
        }

        // 2. Apply creates all valid entries as INACTIVE (incomplete ones without sender profile)
        await using (var db = CreateDbContext())
        {
            var service = new ShippingOriginImportService(new ShippingOriginStore(db), postexReader, new GeographyStore(db));
            var applyReportResult = await service.ImportAsync(false, sourceItems, regionMappings, true, CancellationToken.None);
            applyReportResult.IsSuccess.Should().BeTrue();
            var applyReport = applyReportResult.Value;

            applyReport.DryRun.Should().BeFalse();
            applyReport.CreatedCompleteCount.Should().Be(2);
            applyReport.CreatedIncompleteCount.Should().Be(3);

            var allOrigins = await db.Set<ShippingOrigin>().AsNoTracking().OrderBy(o => o.OriginId).ToListAsync();
            allOrigins.Should().HaveCount(5);
            allOrigins.Should().OnlyContain(o => !o.IsActive);

            allOrigins.Single(o => o.OriginId == "ramsar").HasSenderProfile.Should().BeTrue();
            allOrigins.Single(o => o.OriginId == "mashhad").HasSenderProfile.Should().BeTrue();
            allOrigins.Single(o => o.OriginId == "tabriz").SenderProfile.Should().BeNull();
            allOrigins.Single(o => o.OriginId == "bejestan").SenderProfile.Should().BeNull();
            allOrigins.Single(o => o.OriginId == "city-mismatch").SenderProfile.Should().BeNull();
        }

        // 3. Admin edits ramsar (title, region, coords), activates ramsar; incomplete origin cannot be activated
        await using (var db = CreateDbContext())
        {
            var store = new ShippingOriginStore(db);
            var geoStore = new GeographyStore(db);

            var activateIncomplete = await new SetShippingOriginStatusCommandHandler(store, geoStore)
                .Handle(new SetShippingOriginStatusCommand("bejestan", true), CancellationToken.None);
            activateIncomplete.Status.Should().Be(ResultStatus.Conflict);
            activateIncomplete.ErrorCode.Should().Be(ShippingOriginErrorCodes.SenderProfileRequired);

            var updateRamsar = await new UpdateShippingOriginCommandHandler(store, geoStore)
                .Handle(
                    new UpdateShippingOriginCommand(
                        "ramsar",
                        "انبار مرکزی رامسر",
                        ShippingRegionConfiguration.WestRegionId.Value),
                    CancellationToken.None);
            updateRamsar.IsSuccess.Should().BeTrue();
            updateRamsar.Value.OriginId.Should().Be("ramsar");
            updateRamsar.Value.RegionCode.Should().Be("west");

            var updateSender = await new UpdateShippingOriginSenderProfileCommandHandler(store, geoStore)
                .Handle(
                    new UpdateShippingOriginSenderProfileCommand(
                        "ramsar",
                        new UpsertShippingSenderProfileDto(
                            "سارا", "ویرایش‌شده", "09119998877", "01155229999",
                            "شرکت جدید", null, "رامسر، خیابان ویرایش‌شده، پلاک ۹۹",
                            mazandaranId.Value, ramsarCityId.Value, "4691799999", 36.9169, 50.6584)),
                    CancellationToken.None);
            updateSender.IsSuccess.Should().BeTrue();
            updateSender.Value.SenderProfile!.InternalCityId.Should().Be(ramsarCityId.Value);
            updateSender.Value.SenderProfile.CityMatchStatus.Should().Be(ShippingSenderCityMatchStatuses.Matched);

            var activateRamsar = await new SetShippingOriginStatusCommandHandler(store, geoStore)
                .Handle(new SetShippingOriginStatusCommand("ramsar", true), CancellationToken.None);
            activateRamsar.IsSuccess.Should().BeTrue();
            activateRamsar.Value.IsOperational.Should().BeTrue();
            activateRamsar.Value.HasPickupCoordinates.Should().BeTrue();

            // Catalog output only returns active complete origin with id, title, and region (no PII)
            var catalog = await new ListCatalogShippingOriginsQueryHandler(store)
                .Handle(new ListCatalogShippingOriginsQuery(), CancellationToken.None);
            catalog.Should().ContainSingle();
            catalog[0].OriginId.Should().Be("ramsar");
            catalog[0].DisplayName.Should().Be("انبار مرکزی رامسر");
            catalog[0].Region.Code.Should().Be("west");
            catalog[0].Region.DisplayName.Should().Be("غرب");

            // Filtered catalog by another region returns empty
            var catalogNorth = await new ListCatalogShippingOriginsQueryHandler(store)
                .Handle(new ListCatalogShippingOriginsQuery("north"), CancellationToken.None);
            catalogNorth.Should().BeEmpty();

            // Region with active origin cannot be deactivated
            var deactivateWest = await new UpdateShippingRegionCommandHandler(store)
                .Handle(new UpdateShippingRegionCommand(ShippingRegionConfiguration.WestRegionId.Value, null, false), CancellationToken.None);
            deactivateWest.Status.Should().Be(ResultStatus.Conflict);
            deactivateWest.ErrorCode.Should().Be(ShippingOriginErrorCodes.RegionHasActiveOrigins);
        }

        // 4. Re-running import preserves admin edits and creates zero duplicates
        await using (var db = CreateDbContext())
        {
            var service = new ShippingOriginImportService(new ShippingOriginStore(db), postexReader, new GeographyStore(db));
            var rerunReportResult = await service.ImportAsync(false, sourceItems, regionMappings, true, CancellationToken.None);
            rerunReportResult.IsSuccess.Should().BeTrue();
            var rerunReport = rerunReportResult.Value;

            rerunReport.CreatedCompleteCount.Should().Be(0);
            rerunReport.CreatedIncompleteCount.Should().Be(0);
            rerunReport.SkippedExistingCount.Should().Be(5);

            var allOrigins = await db.Set<ShippingOrigin>().AsNoTracking().ToListAsync();
            allOrigins.Should().HaveCount(5);

            var ramsar = allOrigins.Single(o => o.OriginId == "ramsar");
            ramsar.DisplayName.Should().Be("انبار مرکزی رامسر");
            ramsar.RegionId.Should().Be(ShippingRegionConfiguration.WestRegionId);
            ramsar.IsActive.Should().BeTrue();
            ramsar.SenderProfile!.FirstName.Should().Be("سارا");
            ramsar.SenderProfile.LastName.Should().Be("ویرایش‌شده");
            ramsar.SenderProfile.MobileNo.Should().Be("09119998877");
            ramsar.SenderProfile.Lat.Should().Be(36.9169);
        }
    }

    [CartPostgresFact]
    public async Task ConcurrentActivationAndRegionDeactivationCannotBothCommit()
    {
        var regionId = ShippingRegionConfiguration.NorthRegionId;
        await using (var seed = CreateDbContext())
        {
            var region = await seed.Set<ShippingRegion>().SingleAsync(r => r.Id == regionId);
            var profile = ShippingSenderProfile.Create("First", "Last", "09123456789",
                "02112345678", "Complete address", 573, "Ramsar");
            seed.Add(ShippingOrigin.Create(ShippingOriginId.New(), "ramsar",
                FinancialScope.TarheElahi, "Ramsar", region, profile));
            await seed.SaveChangesAsync();
        }

        await using var deactivateDb = CreateDbContext();
        var deactivateStore = new ShippingOriginStore(deactivateDb);
        var checkedRegion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var activationFinished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var deactivation = deactivateStore.ExecuteMutationAsync(async () =>
        {
            var region = await deactivateStore.GetRegionByIdAsync(regionId,
                FinancialScope.TarheElahi, CancellationToken.None);
            (await deactivateStore.CountActiveOriginsInRegionAsync(regionId, CancellationToken.None))
                .Should().Be(0);
            checkedRegion.SetResult();
            await activationFinished.Task.WaitAsync(TimeSpan.FromSeconds(15));
            region!.Deactivate();
            await deactivateStore.SaveChangesAsync(CancellationToken.None);
            return Result<bool>.Success(true);
        }, CancellationToken.None);

        try
        {
            await checkedRegion.Task.WaitAsync(TimeSpan.FromSeconds(15));
            await using var activateDb = CreateDbContext();
            var activate = await new SetShippingOriginStatusCommandHandler(new ShippingOriginStore(activateDb), new GeographyStore(activateDb))
                .Handle(new SetShippingOriginStatusCommand("ramsar", true), CancellationToken.None);
            activate.IsSuccess.Should().BeTrue();
        }
        finally
        {
            activationFinished.TrySetResult();
        }

        var result = await deactivation;
        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(ShippingOriginErrorCodes.ConcurrentChange);

        await using var verify = CreateDbContext();
        var currentRegion = await verify.Set<ShippingRegion>().SingleAsync(r => r.Id == regionId);
        var origin = await verify.Set<ShippingOrigin>().SingleAsync(o => o.OriginId == "ramsar");
        currentRegion.IsActive.Should().BeTrue();
        origin.IsActive.Should().BeTrue();
    }

    [CartPostgresFact]
    public async Task FutureSellerOriginsAndRegionsAreIsolatedFromTarheElahiApis()
    {
        await using (var db = CreateDbContext())
        {
            var futureRegion = ShippingRegion.Create(
                ShippingRegionId.New(),
                FinancialScope.BuyMoney,
                "bm-central",
                "مرکز بای‌مانی");
            var sender = ShippingSenderProfile.Create(
                "علی", "رضایی", "09123456789", "02133445566",
                "تهران، خیابان ولیعصر، پلاک ۵", 1, "تهران");
            var futureOrigin = ShippingOrigin.Create(
                ShippingOriginId.New(),
                "bm-tehran",
                FinancialScope.BuyMoney,
                "تهران بای‌مانی",
                futureRegion,
                sender,
                isActive: true);

            db.AddRange(futureRegion, futureOrigin);
            await db.SaveChangesAsync();
        }

        await using (var db = CreateDbContext())
        {
            var store = new ShippingOriginStore(db);
            var geoStore = new GeographyStore(db);

            var regions = await new ListAdminShippingRegionsQueryHandler(store)
                .Handle(new ListAdminShippingRegionsQuery(), CancellationToken.None);
            regions.Should().HaveCount(4);
            regions.Should().NotContain(r => r.Code == "bm-central");

            var origins = await new ListAdminShippingOriginsQueryHandler(store, geoStore)
                .Handle(new ListAdminShippingOriginsQuery(), CancellationToken.None);
            origins.Should().BeEmpty();

            var catalog = await new ListCatalogShippingOriginsQueryHandler(store)
                .Handle(new ListCatalogShippingOriginsQuery(), CancellationToken.None);
            catalog.Should().BeEmpty();

            var getOtherSeller = await new GetAdminShippingOriginQueryHandler(store, geoStore)
                .Handle(new GetAdminShippingOriginQuery("bm-tehran"), CancellationToken.None);
            getOtherSeller.Status.Should().Be(ResultStatus.NotFound);
        }
    }
}
