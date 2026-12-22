using ByeMoney.Application.Modules.Geography.Commands;
using ByeMoney.Application.Modules.Geography.Constants;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Geography.Services;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Infrastructure.Modules.Geography.Persistence;
using ByeMoney.Infrastructure.Persistence;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ByeMoney.UnitTests;

public sealed class GeographySyncPostgresTests : IAsyncLifetime
{
    private readonly string _schema = "geosync_test_" + Guid.NewGuid().ToString("N");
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

    private SyncGeographyCommandHandler CreateHandler(
        ApplicationDbContext db,
        IReadOnlyList<PostexProvinceDto> provinces,
        IGeographyStore? storeOverride = null) =>
        new(
            new FakePostexLocalityClient(provinces),
            storeOverride ?? new GeographyStore(db),
            new GeographyReconciliationService());

    [CartPostgresFact]
    public async Task InitialSync_Rerun_AndRename_PreserveInternalIdsCreatedAtAndUpdatedAt()
    {
        var initialDataset = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف"), new(11, "شهر ب")]),
            new(2, "استان دو", [new(20, "شهر ج")])
        };

        ProvinceId province1Id;
        DateTime province1CreatedAt;
        CityId city10Id;
        DateTime city10CreatedAt;
        DateTime city11CreatedAt;

        // 1. Dry-run makes zero DB changes.
        await using (var db = CreateDbContext())
        {
            var dryRun = await CreateHandler(db, initialDataset)
                .Handle(new SyncGeographyCommand(true, null, null), CancellationToken.None);

            dryRun.IsSuccess.Should().BeTrue();
            dryRun.Value.Report.Applied.Should().BeFalse();
            dryRun.Value.Report.Provinces.Inserted.Should().Be(2);
            dryRun.Value.Report.Cities.Inserted.Should().Be(3);
            (await db.Set<Province>().CountAsync()).Should().Be(0);
            (await db.Set<City>().CountAsync()).Should().Be(0);
        }

        // 2. Initial apply with matching fingerprint succeeds.
        var fingerprint = GeographyDatasetFingerprint.Compute(initialDataset);
        await using (var db = CreateDbContext())
        {
            var applied = await CreateHandler(db, initialDataset)
                .Handle(new SyncGeographyCommand(false, fingerprint, null), CancellationToken.None);

            applied.IsSuccess.Should().BeTrue();
            applied.Value.IsBlocked.Should().BeFalse();
            applied.Value.Report.Applied.Should().BeTrue();
            applied.Value.Report.Provinces.Should().Be(new GeographyEntitySyncCounts(2, 0, 0, 0));
            applied.Value.Report.Cities.Should().Be(new GeographyEntitySyncCounts(3, 0, 0, 0));

            var province1 = await db.Set<Province>().AsNoTracking().SingleAsync(p => p.PostexCode == 1);
            var city10 = await db.Set<City>().AsNoTracking().SingleAsync(c => c.PostexCode == 10);
            var city11 = await db.Set<City>().AsNoTracking().SingleAsync(c => c.PostexCode == 11);

            province1Id = province1.Id;
            province1CreatedAt = province1.CreatedAtUtc;
            city10Id = city10.Id;
            city10CreatedAt = city10.CreatedAtUtc;
            city11CreatedAt = city11.CreatedAtUtc;
        }

        // 3. Re-run without changes causes zero updates and keeps UpdatedAt null.
        await using (var db = CreateDbContext())
        {
            var rerun = await CreateHandler(db, initialDataset)
                .Handle(new SyncGeographyCommand(false, fingerprint, null), CancellationToken.None);

            rerun.IsSuccess.Should().BeTrue();
            rerun.Value.Report.Provinces.Should().Be(new GeographyEntitySyncCounts(0, 0, 2, 0));
            rerun.Value.Report.Cities.Should().Be(new GeographyEntitySyncCounts(0, 0, 3, 0));

            var province1 = await db.Set<Province>().AsNoTracking().SingleAsync(p => p.PostexCode == 1);
            var city10 = await db.Set<City>().AsNoTracking().SingleAsync(c => c.PostexCode == 10);
            province1.UpdatedAt.Should().BeNull();
            city10.UpdatedAt.Should().BeNull();
        }

        // 4. Rename with same PostexCode & province preserves Id and CreatedAtUtc.
        var renamedDataset = new List<PostexProvinceDto>
        {
            new(1, "استان یک جدید", [new(10, "شهر الف جدید"), new(11, "شهر ب")]),
            new(2, "استان دو", [new(20, "شهر ج")])
        };

        await using (var db = CreateDbContext())
        {
            var rename = await CreateHandler(db, renamedDataset)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);

            rename.IsSuccess.Should().BeTrue();
            rename.Value.Report.Provinces.Should().Be(new GeographyEntitySyncCounts(0, 1, 1, 0));
            rename.Value.Report.Cities.Should().Be(new GeographyEntitySyncCounts(0, 1, 2, 0));

            var province1 = await db.Set<Province>().AsNoTracking().SingleAsync(p => p.PostexCode == 1);
            var city10 = await db.Set<City>().AsNoTracking().SingleAsync(c => c.PostexCode == 10);
            var city11 = await db.Set<City>().AsNoTracking().SingleAsync(c => c.PostexCode == 11);

            province1.Id.Should().Be(province1Id);
            province1.CreatedAtUtc.Should().Be(province1CreatedAt);
            province1.Name.Should().Be("استان یک جدید");
            province1.UpdatedAt.Should().NotBeNull();

            city10.Id.Should().Be(city10Id);
            city10.CreatedAtUtc.Should().Be(city10CreatedAt);
            city10.Name.Should().Be("شهر الف جدید");
            city10.UpdatedAt.Should().NotBeNull();

            city11.CreatedAtUtc.Should().Be(city11CreatedAt);
            city11.UpdatedAt.Should().BeNull();
        }
    }

    [CartPostgresFact]
    public async Task FingerprintMismatch_BlocksWriteBeforeOpeningTransaction()
    {
        var dataset = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر یک")])
        };

        await using var db = CreateDbContext();
        var wrongFingerprint = new string('0', 64);
        var result = await CreateHandler(db, dataset)
            .Handle(new SyncGeographyCommand(false, wrongFingerprint, null), CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.ErrorCode.Should().Be(GeographySyncErrorCodes.DatasetChanged);
        (await db.Set<Province>().CountAsync()).Should().Be(0);
    }

    [CartPostgresFact]
    public async Task MissingExistingCode_ProvinceMismatch_AndSuspiciousCodeChange_BlockWithoutMutatingDb()
    {
        var initial = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف"), new(11, "شهر ب")]),
            new(2, "استان دو", [new(20, "شهر ج")])
        };

        await using (var db = CreateDbContext())
        {
            var seed = await CreateHandler(db, initial)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
            seed.IsSuccess.Should().BeTrue();
        }

        // Missing existing city
        var missingCity = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف")]),
            new(2, "استان دو", [new(20, "شهر ج")])
        };
        await using (var db = CreateDbContext())
        {
            var res = await CreateHandler(db, missingCity)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
            res.IsSuccess.Should().BeTrue();
            res.Value.IsBlocked.Should().BeTrue();
            res.Value.Report.Applied.Should().BeFalse();
            res.Value.Report.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.MissingExistingCity && i.PostexCode == 11);
        }

        // Province mismatch for existing city
        var provinceMismatch = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف")]),
            new(2, "استان دو", [new(11, "شهر ب"), new(20, "شهر ج")])
        };
        await using (var db = CreateDbContext())
        {
            var res = await CreateHandler(db, provinceMismatch)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
            res.Value.IsBlocked.Should().BeTrue();
            res.Value.Report.Issues.Should().Contain(i => i.Code == GeographyIssueCodes.CityProvinceMismatch && i.PostexCode == 11);
        }

        // Suspicious code change (same name & province, different PostexCode)
        var suspiciousCodeChange = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر الف"), new(999, "شهر ب")]),
            new(2, "استان دو", [new(20, "شهر ج")])
        };
        await using (var db = CreateDbContext())
        {
            var res = await CreateHandler(db, suspiciousCodeChange)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
            res.Value.IsBlocked.Should().BeTrue();
            res.Value.Report.Issues.Should().Contain(i =>
                i.Code == GeographyIssueCodes.SuspiciousCityCodeChange &&
                i.PostexCode == 11 &&
                i.RelatedPostexCode == 999);
        }

        // Verify original DB state is untouched.
        await using (var verify = CreateDbContext())
        {
            (await verify.Set<Province>().CountAsync()).Should().Be(2);
            (await verify.Set<City>().CountAsync()).Should().Be(3);
            var city11 = await verify.Set<City>().AsNoTracking().SingleAsync(c => c.PostexCode == 11);
            var province1 = await verify.Set<Province>().AsNoTracking().SingleAsync(p => p.PostexCode == 1);
            city11.ProvinceId.Should().Be(province1.Id);
        }
    }

    [CartPostgresFact]
    public async Task MidOperationFailure_RollsBackAtomically()
    {
        var dataset = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر یک")])
        };

        await using (var db = CreateDbContext())
        {
            var failingStore = new FailingSaveGeographyStore(new GeographyStore(db));
            var act = () => CreateHandler(db, dataset, failingStore)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);

            await act.Should().ThrowAsync<InvalidOperationException>()
                .WithMessage("Simulated persistence failure.");
        }

        await using (var verify = CreateDbContext())
        {
            (await verify.Set<Province>().CountAsync()).Should().Be(0);
            (await verify.Set<City>().CountAsync()).Should().Be(0);
        }
    }

    [CartPostgresFact]
    public async Task ConcurrentSync_OnEmptyDatabase_CommitsOneAndConflictsOtherWithoutDuplicates()
    {
        var dataset = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر یک"), new(11, "شهر دو")]),
            new(2, "استان دو", [new(20, "شهر سه")])
        };

        using var startGate = new ManualResetEventSlim(false);
        var task1 = Task.Run(async () =>
        {
            await using var db = CreateDbContext();
            startGate.Wait();
            return await CreateHandler(db, dataset)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
        });

        var task2 = Task.Run(async () =>
        {
            await using var db = CreateDbContext();
            startGate.Wait();
            return await CreateHandler(db, dataset)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
        });

        startGate.Set();
        var results = await Task.WhenAll(task1, task2);

        results.Count(r => r.IsSuccess).Should().BeGreaterThanOrEqualTo(1);
        foreach (var failed in results.Where(r => !r.IsSuccess))
        {
            failed.ErrorCode.Should().Be(GeographySyncErrorCodes.ConcurrentChange);
        }

        await using var verify = CreateDbContext();
        (await verify.Set<Province>().CountAsync()).Should().Be(2);
        (await verify.Set<City>().CountAsync()).Should().Be(3);
    }

    [CartPostgresFact]
    public async Task ConcurrentSync_OnPopulatedDatabase_KeepsConsistentState()
    {
        var initial = new List<PostexProvinceDto>
        {
            new(1, "استان یک", [new(10, "شهر یک")])
        };
        await using (var db = CreateDbContext())
        {
            (await CreateHandler(db, initial)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None))
                .IsSuccess.Should().BeTrue();
        }

        var updatedA = new List<PostexProvinceDto>
        {
            new(1, "استان الف", [new(10, "شهر الف")])
        };
        var updatedB = new List<PostexProvinceDto>
        {
            new(1, "استان ب", [new(10, "شهر ب")])
        };

        using var startGate = new ManualResetEventSlim(false);
        var taskA = Task.Run(async () =>
        {
            await using var db = CreateDbContext();
            startGate.Wait();
            return await CreateHandler(db, updatedA)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
        });
        var taskB = Task.Run(async () =>
        {
            await using var db = CreateDbContext();
            startGate.Wait();
            return await CreateHandler(db, updatedB)
                .Handle(new SyncGeographyCommand(false, null, null), CancellationToken.None);
        });

        startGate.Set();
        var results = await Task.WhenAll(taskA, taskB);

        results.Count(r => r.IsSuccess).Should().BeGreaterThanOrEqualTo(1);
        foreach (var failed in results.Where(r => !r.IsSuccess))
        {
            failed.ErrorCode.Should().Be(GeographySyncErrorCodes.ConcurrentChange);
        }

        await using var verify = CreateDbContext();
        var province = await verify.Set<Province>().AsNoTracking().SingleAsync();
        var city = await verify.Set<City>().AsNoTracking().SingleAsync();

        // Both province and city names must come from the same committed transaction (no torn state).
        var validA = province.Name == "استان الف" && city.Name == "شهر الف";
        var validB = province.Name == "استان ب" && city.Name == "شهر ب";
        (validA || validB).Should().BeTrue();
    }

    private sealed class FakePostexLocalityClient(IReadOnlyList<PostexProvinceDto> provinces) : IPostexLocalityClient
    {
        public bool IsConfigured => true;

        public Task<PostexLocalityFetchResult> FetchAllLocalitiesAsync(CancellationToken ct) =>
            Task.FromResult(new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Succeeded,
                provinces,
                200,
                []));
    }

    private sealed class FailingSaveGeographyStore(IGeographyStore inner) : IGeographyStore
    {
        public Task<IReadOnlyList<Province>> GetAllProvincesAsync(CancellationToken ct) =>
            inner.GetAllProvincesAsync(ct);

        public Task<IReadOnlyList<City>> GetAllCitiesAsync(CancellationToken ct) =>
            inner.GetAllCitiesAsync(ct);

        public void AddProvince(Province province) => inner.AddProvince(province);

        public void AddCity(City city) => inner.AddCity(city);

        public Task<Result<T>> ExecuteSerializableAsync<T>(
            Func<Task<Result<T>>> operation,
            CancellationToken ct) =>
            inner.ExecuteSerializableAsync(operation, ct);

        public Task<GeographySaveResult> SaveChangesAsync(CancellationToken ct) =>
            throw new InvalidOperationException("Simulated persistence failure.");
    }
}
