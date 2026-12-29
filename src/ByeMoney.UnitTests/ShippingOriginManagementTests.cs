using System.Reflection;
using System.Text.Json;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Geography.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Modules.PostexIntegration;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class ShippingOriginManagementTests
{
    private static void SetupMutation<T>(Mock<IShippingOriginStore> store)
    {
        store.Setup(s => s.ExecuteMutationAsync(
                It.IsAny<Func<Task<Result<T>>>>(), It.IsAny<CancellationToken>()))
            .Returns((Func<Task<Result<T>>> operation, CancellationToken _) => operation());
    }

    private static readonly ProvinceId MazandaranId = ProvinceId.New();
    private static readonly ProvinceId GilanId = ProvinceId.New();
    private static readonly CityId RamsarCityId = CityId.New();
    private static readonly CityId RashtCityId = CityId.New();

    private static Province MazandaranProvince() => Province.Create(MazandaranId, "مازندران", 21);
    private static Province GilanProvince() => Province.Create(GilanId, "گیلان", 25);
    private static City RamsarCity() => City.Create(RamsarCityId, MazandaranId, "رامسر", 573);
    private static City RashtCity() => City.Create(RashtCityId, GilanId, "رشت", 1);

    private static Mock<IGeographyStore> CreateGeographyMock()
    {
        var geo = new Mock<IGeographyStore>();
        var mazandaran = MazandaranProvince();
        var gilan = GilanProvince();
        var ramsar = RamsarCity();
        var rasht = RashtCity();

        geo.Setup(g => g.GetCityByIdReadOnlyAsync(RamsarCityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ramsar);
        geo.Setup(g => g.GetCityByIdReadOnlyAsync(RashtCityId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(rasht);
        geo.Setup(g => g.GetProvinceByIdReadOnlyAsync(MazandaranId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(mazandaran);
        geo.Setup(g => g.GetProvinceByIdReadOnlyAsync(GilanId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(gilan);
        geo.Setup(g => g.GetAllCitiesReadOnlyAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([ramsar, rasht]);
        return geo;
    }

    private static UpsertShippingSenderProfileDto ValidUpsertSenderDto(
        Guid? provinceId = null,
        Guid? internalCityId = null,
        string mobileNo = "09112223344",
        string telephoneNo = "01155223344",
        string address = "رامسر، خیابان شهید مطهری، پلاک ۱۲",
        double? lat = 36.9169,
        double? lon = 50.6584) =>
        new(
            FirstName: "علی",
            LastName: "رضایی",
            MobileNo: mobileNo,
            TelephoneNo: telephoneNo,
            CompanyName: "شرکت خاک تا افلاک",
            NationalCode: null,
            Address: address,
            ProvinceId: provinceId ?? MazandaranId.Value,
            InternalCityId: internalCityId ?? RamsarCityId.Value,
            PostCode: "4691712345",
            Lat: lat,
            Lon: lon);

    private static ShippingSenderProfileDto ValidSenderDto(
        int cityId = 573,
        string cityName = "رامسر",
        string mobileNo = "09112223344",
        string telephoneNo = "01155223344",
        string address = "رامسر، خیابان شهید مطهری، پلاک ۱۲",
        double? lat = 36.9169,
        double? lon = 50.6584) =>
        new(
            FirstName: "علی",
            LastName: "رضایی",
            MobileNo: mobileNo,
            TelephoneNo: telephoneNo,
            CompanyName: "شرکت خاک تا افلاک",
            NationalCode: null,
            Address: address,
            CityId: cityId,
            CityName: cityName,
            InternalCityId: RamsarCityId.Value,
            ProvinceId: MazandaranId.Value,
            ProvinceName: "مازندران",
            CityMatchStatus: ShippingSenderCityMatchStatuses.Matched,
            PostCode: "4691712345",
            Lat: lat,
            Lon: lon);

    [Fact]
    public void CatalogResponseContractContainsNoSenderPersonalInformation()
    {
        var originProps = typeof(CatalogShippingOriginResponse)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToArray();

        originProps.Should().BeEquivalentTo(["OriginId", "DisplayName", "Region"]);

        var regionProps = typeof(CatalogShippingRegionResponse)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToArray();

        regionProps.Should().BeEquivalentTo(["Id", "Code", "DisplayName"]);
    }

    [Fact]
    public void ControllersEnforceExpectedAuthPoliciesAndScopeOfRegionManagement()
    {
        typeof(ShippingOriginsController)
            .GetCustomAttribute<AllowAnonymousAttribute>()
            .Should().NotBeNull();

        typeof(AdminShippingRegionsController)
            .GetCustomAttribute<AuthorizeAttribute>()!
            .Policy.Should().Be(PolicyNames.RequireCoursesManage);

        typeof(AdminShippingOriginsController)
            .GetCustomAttribute<AuthorizeAttribute>()!
            .Policy.Should().Be(PolicyNames.RequireCoursesManage);

        // Regions support create (POST) and update (PUT), without delete.
        var regionMethods = typeof(AdminShippingRegionsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        regionMethods.Should().Contain(m => m.GetCustomAttribute<HttpPostAttribute>() != null);
        regionMethods.Should().NotContain(m => m.GetCustomAttribute<HttpDeleteAttribute>() != null);
    }

    [Fact]
    public void ValidatorsRejectInvalidInputsAndCoordinates()
    {
        var createValidator = new CreateShippingOriginCommandValidator();
        createValidator.Validate(new CreateShippingOriginCommand("Bad_Slug", "رامسر", Guid.NewGuid()))
            .IsValid.Should().BeFalse();

        createValidator.Validate(new CreateShippingOriginCommand("ramsar", "   ", Guid.NewGuid()))
            .IsValid.Should().BeFalse();

        createValidator.Validate(new CreateShippingOriginCommand("ramsar", "رامسر", Guid.Empty))
            .IsValid.Should().BeFalse();

        createValidator.Validate(new CreateShippingOriginCommand(
                "ramsar",
                "رامسر",
                Guid.NewGuid(),
                ValidUpsertSenderDto(lat: 36.9, lon: null)))
            .IsValid.Should().BeFalse();

        createValidator.Validate(new CreateShippingOriginCommand(
                "ramsar",
                "رامسر",
                Guid.NewGuid(),
                ValidUpsertSenderDto(internalCityId: Guid.Empty)))
            .IsValid.Should().BeFalse();

        createValidator.Validate(new CreateShippingOriginCommand(
                "ramsar",
                "رامسر",
                Guid.NewGuid(),
                ValidUpsertSenderDto(provinceId: Guid.Empty)))
            .IsValid.Should().BeFalse();

        var updateRegionValidator = new UpdateShippingRegionCommandValidator();
        updateRegionValidator.Validate(new UpdateShippingRegionCommand(Guid.NewGuid(), null, null))
            .IsValid.Should().BeFalse();

        var updateOriginValidator = new UpdateShippingOriginCommandValidator();
        updateOriginValidator.Validate(new UpdateShippingOriginCommand("ramsar", null, null))
            .IsValid.Should().BeFalse();

        var importValidator = new ImportShippingOriginsCommandValidator();
        importValidator.Validate(new ImportShippingOriginsCommand(true, [null!]))
            .IsValid.Should().BeFalse();

        importValidator.Validate(new ImportShippingOriginsCommand(
                true, [new("ramsar", "Ramsar", 573, "Ramsar", "north", null)], [null!]))
            .IsValid.Should().BeFalse();

        importValidator.Validate(new ImportShippingOriginsCommand(true, []))
            .IsValid.Should().BeFalse();
    }

    [Fact]
    public async Task CreateOriginRejectsDuplicateAndIncompleteOrSampleActivation()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var store = new Mock<IShippingOriginStore>();
        SetupMutation<AdminShippingOriginResponse>(store);
        SetupMutation<AdminShippingRegionResponse>(store);
        store.Setup(s => s.GetRegionByIdAsync(north.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(north);
        store.Setup(s => s.GetOriginBySlugAsync("ramsar", It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShippingOrigin?)null);
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.Saved);

        var geo = CreateGeographyMock();
        var handler = new CreateShippingOriginCommandHandler(store.Object, geo.Object);

        // Active without sender profile -> rejected
        var missingSender = await handler.Handle(
            new CreateShippingOriginCommand("ramsar", "رامسر", north.Id.Value, SenderProfile: null, IsActive: true),
            CancellationToken.None);
        missingSender.Status.Should().Be(ResultStatus.Conflict);
        missingSender.ErrorCode.Should().Be(ShippingOriginErrorCodes.SenderProfileRequired);

        // Active with sample mobile -> rejected
        var sampleSender = await handler.Handle(
            new CreateShippingOriginCommand(
                "ramsar",
                "رامسر",
                north.Id.Value,
                ValidUpsertSenderDto(mobileNo: ShippingSenderProfileInspector.SampleMobileNo),
                IsActive: true),
            CancellationToken.None);
        sampleSender.Status.Should().Be(ResultStatus.Conflict);
        sampleSender.ErrorCode.Should().Be(ShippingOriginErrorCodes.SenderSampleProfile);

        // Active with bare city name address -> rejected
        var bareAddress = await handler.Handle(
            new CreateShippingOriginCommand(
                "ramsar",
                "رامسر",
                north.Id.Value,
                ValidUpsertSenderDto(address: "رامسر"),
                IsActive: true),
            CancellationToken.None);
        bareAddress.Status.Should().Be(ResultStatus.Conflict);
        bareAddress.ErrorCode.Should().Be(ShippingOriginErrorCodes.SenderSampleProfile);

        // Draft inactive without sender -> allowed
        var draft = await handler.Handle(
            new CreateShippingOriginCommand("ramsar", "رامسر", north.Id.Value, SenderProfile: null, IsActive: false),
            CancellationToken.None);
        draft.IsSuccess.Should().BeTrue();
        draft.Value.IsActive.Should().BeFalse();
        draft.Value.HasSenderProfile.Should().BeFalse();
        draft.Value.IsOperational.Should().BeFalse();
    }

    [Fact]
    public async Task CannotDeactivateRegionWithActiveOriginsOrClearSenderOnActiveOrigin()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var sender = ShippingSenderProfileInspector.ToDomain(ValidSenderDto());
        var activeOrigin = ShippingOrigin.Create(
            ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north, sender, isActive: true);

        var store = new Mock<IShippingOriginStore>();
        SetupMutation<AdminShippingOriginResponse>(store);
        SetupMutation<AdminShippingRegionResponse>(store);
        store.Setup(s => s.GetRegionByIdAsync(north.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(north);
        store.Setup(s => s.CountActiveOriginsInRegionAsync(north.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        store.Setup(s => s.GetOriginBySlugForSellerAsync("ramsar", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(activeOrigin);

        var regionHandler = new UpdateShippingRegionCommandHandler(store.Object);
        var deactivateRegion = await regionHandler.Handle(
            new UpdateShippingRegionCommand(north.Id.Value, null, false),
            CancellationToken.None);
        deactivateRegion.Status.Should().Be(ResultStatus.Conflict);
        deactivateRegion.ErrorCode.Should().Be(ShippingOriginErrorCodes.RegionHasActiveOrigins);

        var geo = CreateGeographyMock();
        var senderHandler = new UpdateShippingOriginSenderProfileCommandHandler(store.Object, geo.Object);
        var clearSender = await senderHandler.Handle(
            new UpdateShippingOriginSenderProfileCommand("ramsar", null),
            CancellationToken.None);
        clearSender.Status.Should().Be(ResultStatus.Conflict);
        clearSender.ErrorCode.Should().Be(ShippingOriginErrorCodes.ActiveRequiresSenderProfile);
        geo.VerifyNoOtherCalls();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreatingConfiguredOriginReportsCatalogSyncWithoutMisreportingLocalSave(bool synced)
    {
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var store = new Mock<IShippingOriginStore>();
        SetupMutation<AdminShippingOriginResponse>(store);
        store.Setup(s => s.GetRegionByIdAsync(region.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(region);
        store.Setup(s => s.GetOriginBySlugAsync("ramsar", It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShippingOrigin?)null);
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.Saved);
        var client = new Mock<ITarhElahiIntegrationClient>();
        client.Setup(c => c.UpsertShippingOriginAsync("ramsar", "رامسر", 573, It.IsAny<CancellationToken>()))
            .ReturnsAsync(synced);

        var handler = new CreateShippingOriginCommandHandler(store.Object, CreateGeographyMock().Object, tarhElahiClient: client.Object);
        var result = await handler.Handle(
            new CreateShippingOriginCommand("ramsar", "رامسر", region.Id.Value, ValidUpsertSenderDto()),
            CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.CatalogSyncSucceeded.Should().Be(synced);
        client.Verify(c => c.UpsertShippingOriginAsync("ramsar", "رامسر", 573, It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ListCatalogOriginsIgnoresInvalidRegionSlug()
    {
        var store = new Mock<IShippingOriginStore>(MockBehavior.Strict);
        var handler = new ListCatalogShippingOriginsQueryHandler(store.Object);

        var result = await handler.Handle(new ListCatalogShippingOriginsQuery("Invalid_Slug"), CancellationToken.None);

        result.Should().BeEmpty();
        store.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task ImportReturnsConflictWhenAtomicSaveReportsDuplicateOrigin()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "North");
        var store = new Mock<IShippingOriginStore>();
        SetupMutation<ImportShippingOriginsReport>(store);
        store.Setup(s => s.GetRegionsForSellerAsync(FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new[] { north });
        store.Setup(s => s.GetOriginsBySlugsAsync(It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<string, ShippingOrigin>());
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.DuplicateOriginId);

        var reader = new Mock<IPostexLegacyOriginReader>(MockBehavior.Strict);
        var geo = CreateGeographyMock();
        var service = new ShippingOriginImportService(store.Object, reader.Object, geo.Object);
        var result = await service.ImportAsync(
            false,
            [new("ramsar", "Ramsar", 573, "Ramsar", "north", null),
             new("rasht", "Rasht", 1, "Rasht", "north", null)],
            null, false, CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(ShippingOriginErrorCodes.OriginAlreadyExists);
        store.Verify(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public void MalformedConfiguredCoordinatesAreNotTreatedAsMissing()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Postex:Origins:ramsar:Lat"] = "invalid",
                ["Postex:Origins:ramsar:Lon"] = "invalid"
            })
            .Build();
        var data = new PostexLegacyOriginReader(configuration).ReadConfiguredOrigins()["ramsar"];

        ShippingSenderProfileInspector.TryBuildFromLegacy(
            data, out var profile, out var issues).Should().BeFalse();
        profile.Should().BeNull();
        issues.Should().Contain(i => i.Code == ShippingOriginImportIssueCodes.InvalidSenderCoordinates);
        issues.Should().NotContain(i => i.Code == ShippingOriginImportIssueCodes.MissingPickupCoordinates);
    }

    [Fact]
    public void PostexLegacyOriginReaderDoesNotInjectDummyDefaultsAndPreservesLegacySenderFallback()
    {
        var partialConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Postex:Origins:bejestan:CityId"] = "294",
                ["Postex:Origins:bejestan:CityName"] = "بجستان"
            })
            .Build();

        var partialReader = new PostexLegacyOriginReader(partialConfig);
        var origins = partialReader.ReadConfiguredOrigins();

        origins.Should().ContainKey("bejestan");
        origins["bejestan"].CityId.Should().Be(294);
        origins["bejestan"].CityName.Should().Be("بجستان");
        origins["bejestan"].FirstName.Should().BeNull();
        origins["bejestan"].MobileNo.Should().BeNull();
        origins["bejestan"].TelephoneNo.Should().BeNull();
        origins["bejestan"].Address.Should().BeNull();

        var legacySenderConfig = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Postex:Sender:CityId"] = "573",
                ["Postex:Sender:CityName"] = "رامسر"
            })
            .Build();

        var legacyReader = new PostexLegacyOriginReader(legacySenderConfig);
        var legacyOrigins = legacyReader.ReadConfiguredOrigins();

        legacyOrigins.Should().ContainKey(PostexOptions.DefaultOriginId);
        legacyOrigins[PostexOptions.DefaultOriginId].CityId.Should().Be(573);
        legacyOrigins[PostexOptions.DefaultOriginId].MobileNo.Should().BeNull();
    }

    [Fact]
    public void UpsertSenderProfileDtoRejectsManualCityIdAndCityName()
    {
        var json = $$"""
            {
              "firstName": "علی",
              "lastName": "رضایی",
              "mobileNo": "09112223344",
              "telephoneNo": "01155223344",
              "address": "رامسر، خیابان شهید مطهری، پلاک ۱۲",
              "provinceId": "{{MazandaranId.Value}}",
              "internalCityId": "{{RamsarCityId.Value}}",
              "cityId": 573,
              "cityName": "رامسر"
            }
            """;

        var act = () => JsonSerializer.Deserialize<UpsertShippingSenderProfileDto>(
            json,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

        act.Should().Throw<JsonException>();
    }

    [Fact]
    public async Task UpdateSenderProfileValidatesCityAndProvinceAndPopulatesAuthoritativeCityFields()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var origin = ShippingOrigin.Create(
            ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north, isActive: false);

        var store = new Mock<IShippingOriginStore>();
        SetupMutation<AdminShippingOriginResponse>(store);
        store.Setup(s => s.GetOriginBySlugForSellerAsync("ramsar", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(origin);
        store.Setup(s => s.GetRegionByIdAsync(north.Id, FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(north);
        store.Setup(s => s.GetOriginIdsWithSettingsAsync(It.IsAny<IReadOnlyCollection<ShippingOriginId>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<ShippingOriginId>());
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.Saved);

        var geo = CreateGeographyMock();
        var handler = new UpdateShippingOriginSenderProfileCommandHandler(store.Object, geo.Object);

        // Non-existent city -> 404 SENDER_CITY_NOT_FOUND
        var missingCity = await handler.Handle(
            new UpdateShippingOriginSenderProfileCommand(
                "ramsar",
                ValidUpsertSenderDto(internalCityId: Guid.NewGuid())),
            CancellationToken.None);
        missingCity.Status.Should().Be(ResultStatus.NotFound);
        missingCity.ErrorCode.Should().Be(ShippingOriginErrorCodes.CityNotFound);

        // City belonging to another province -> 400 SENDER_CITY_PROVINCE_MISMATCH
        var mismatchProvince = await handler.Handle(
            new UpdateShippingOriginSenderProfileCommand(
                "ramsar",
                ValidUpsertSenderDto(provinceId: GilanId.Value, internalCityId: RamsarCityId.Value)),
            CancellationToken.None);
        mismatchProvince.Status.Should().Be(ResultStatus.Failure);
        mismatchProvince.ErrorCode.Should().Be(ShippingOriginErrorCodes.CityProvinceMismatch);

        // Valid selection -> server populates official Postex code, name, and Matched status
        var saved = await handler.Handle(
            new UpdateShippingOriginSenderProfileCommand("ramsar", ValidUpsertSenderDto()),
            CancellationToken.None);
        saved.IsSuccess.Should().BeTrue();
        saved.Value.SenderProfile.Should().NotBeNull();
        saved.Value.SenderProfile!.CityId.Should().Be(573);
        saved.Value.SenderProfile.CityName.Should().Be("رامسر");
        saved.Value.SenderProfile.InternalCityId.Should().Be(RamsarCityId.Value);
        saved.Value.SenderProfile.ProvinceId.Should().Be(MazandaranId.Value);
        saved.Value.SenderProfile.ProvinceName.Should().Be("مازندران");
        saved.Value.SenderProfile.CityMatchStatus.Should().Be(ShippingSenderCityMatchStatuses.Matched);
    }

    [Fact]
    public void LegacyImportFlagsCityNameMismatchAndMissingGeographyWithoutOverwriting()
    {
        var geoCities = new Dictionary<int, City>
        {
            [573] = RamsarCity()
        };

        // Name mismatch: stored "رامسر جدید" vs official "رامسر"
        var mismatchData = new LegacyPostexSenderData(
            "علی", "رضایی", "09112223344", "01155223344", null, null,
            "خیابان شهید مطهری، پلاک ۱۲", 573, "رامسر جدید", null, 36.9, 50.6);

        ShippingSenderProfileInspector.TryBuildFromLegacy(
            mismatchData, out var mismatchProfile, out var mismatchIssues, geoCities).Should().BeTrue();
        mismatchProfile.Should().NotBeNull();
        mismatchProfile!.InternalCityId.Should().BeNull();
        mismatchProfile.CityName.Should().Be("رامسر جدید");
        mismatchIssues.Should().Contain(i => i.Code == ShippingOriginImportIssueCodes.SenderCityNameMismatch);

        // Code not found in geography
        var missingGeoData = new LegacyPostexSenderData(
            "علی", "رضایی", "09112223344", "01155223344", null, null,
            "خیابان امام، پلاک ۵", 999, "شهر نامعلوم", null, 36.9, 50.6);

        ShippingSenderProfileInspector.TryBuildFromLegacy(
            missingGeoData, out var missingProfile, out var missingIssues, geoCities).Should().BeTrue();
        missingProfile.Should().NotBeNull();
        missingProfile!.InternalCityId.Should().BeNull();
        missingIssues.Should().Contain(i => i.Code == ShippingOriginImportIssueCodes.SenderCityNotInGeography);

        // Exact match: links InternalCityId
        var exactData = new LegacyPostexSenderData(
            "علی", "رضایی", "09112223344", "01155223344", null, null,
            "خیابان شهید مطهری، پلاک ۱۲", 573, "رامسر", null, 36.9, 50.6);

        ShippingSenderProfileInspector.TryBuildFromLegacy(
            exactData, out var exactProfile, out var exactIssues, geoCities).Should().BeTrue();
        exactProfile.Should().NotBeNull();
        exactProfile!.InternalCityId.Should().Be(RamsarCityId);
        exactIssues.Should().NotContain(i =>
            i.Code == ShippingOriginImportIssueCodes.SenderCityNameMismatch
            || i.Code == ShippingOriginImportIssueCodes.SenderCityNotInGeography);
    }

    [Fact]
    public void CreateShippingRegionValidatorRejectsInvalidCodeAndDisplayName()
    {
        var validator = new CreateShippingRegionCommandValidator();

        validator.Validate(new CreateShippingRegionCommand("", "مرکز")).IsValid.Should().BeFalse();
        validator.Validate(new CreateShippingRegionCommand("Central_Hub", "مرکز")).IsValid.Should().BeFalse();
        validator.Validate(new CreateShippingRegionCommand("central-hub", "   ")).IsValid.Should().BeFalse();
        validator.Validate(new CreateShippingRegionCommand(
                "central-hub",
                new string('a', ShippingRegion.DisplayNameMaxLength + 1)))
            .IsValid.Should().BeFalse();

        validator.Validate(new CreateShippingRegionCommand("central-hub", "مرکز", IsActive: false))
            .IsValid.Should().BeTrue();
        validator.Validate(new CreateShippingRegionCommand(" central-hub ", " مرکز ", IsActive: true))
            .IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task CreateShippingRegionHandlerCreatesRegionAndRejectsDuplicateCode()
    {
        var store = new Mock<IShippingOriginStore>();
        SetupMutation<AdminShippingRegionResponse>(store);

        var existingRegion = ShippingRegion.Create(
            ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");

        store.Setup(s => s.GetRegionByCodeAsync("north", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existingRegion);
        store.Setup(s => s.GetRegionByCodeAsync("central-hub", FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync((ShippingRegion?)null);
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.Saved);

        var handler = new CreateShippingRegionCommandHandler(store.Object);

        var duplicate = await handler.Handle(
            new CreateShippingRegionCommand("north", "شمال تکراری"),
            CancellationToken.None);
        duplicate.Status.Should().Be(ResultStatus.Conflict);
        duplicate.ErrorCode.Should().Be(ShippingOriginErrorCodes.RegionAlreadyExists);
        store.Verify(s => s.AddRegion(It.IsAny<ShippingRegion>()), Times.Never);

        var created = await handler.Handle(
            new CreateShippingRegionCommand(" central-hub ", " هاب مرکزی ", IsActive: false),
            CancellationToken.None);
        created.IsSuccess.Should().BeTrue();
        created.Value!.Code.Should().Be("central-hub");
        created.Value.DisplayName.Should().Be("هاب مرکزی");
        created.Value.IsActive.Should().BeFalse();
        created.Value.OriginCount.Should().Be(0);
        created.Value.ActiveOriginCount.Should().Be(0);
        store.Verify(s => s.AddRegion(It.Is<ShippingRegion>(
            r => r.Code == "central-hub"
                 && r.DisplayName == "هاب مرکزی"
                 && r.SellerId == FinancialScope.TarheElahi
                 && !r.IsActive)), Times.Once);

        // Concurrent unique index violation -> 409 REGION_ALREADY_EXISTS
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.DuplicateRegionCode);
        var concurrentDuplicate = await handler.Handle(
            new CreateShippingRegionCommand("central-hub", "هاب مرکزی"),
            CancellationToken.None);
        concurrentDuplicate.Status.Should().Be(ResultStatus.Conflict);
        concurrentDuplicate.ErrorCode.Should().Be(ShippingOriginErrorCodes.RegionAlreadyExists);
    }
}
