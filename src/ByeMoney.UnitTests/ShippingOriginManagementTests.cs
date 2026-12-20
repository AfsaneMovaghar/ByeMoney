using System.Reflection;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Commands;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Queries;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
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

        // No create or delete endpoints for regions in this task (only 4 current regions).
        var regionMethods = typeof(AdminShippingRegionsController)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        regionMethods.Should().NotContain(m => m.GetCustomAttribute<HttpPostAttribute>() != null);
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
                ValidSenderDto(lat: 36.9, lon: null)))
            .IsValid.Should().BeFalse();

        createValidator.Validate(new CreateShippingOriginCommand(
                "ramsar",
                "رامسر",
                Guid.NewGuid(),
                ValidSenderDto(cityId: 0)))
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

        var handler = new CreateShippingOriginCommandHandler(store.Object);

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
                ValidSenderDto(mobileNo: ShippingSenderProfileInspector.SampleMobileNo),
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
                ValidSenderDto(address: "رامسر"),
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

        var senderHandler = new UpdateShippingOriginSenderProfileCommandHandler(store.Object);
        var clearSender = await senderHandler.Handle(
            new UpdateShippingOriginSenderProfileCommand("ramsar", null),
            CancellationToken.None);
        clearSender.Status.Should().Be(ResultStatus.Conflict);
        clearSender.ErrorCode.Should().Be(ShippingOriginErrorCodes.ActiveRequiresSenderProfile);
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
        var service = new ShippingOriginImportService(store.Object, reader.Object);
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
}
