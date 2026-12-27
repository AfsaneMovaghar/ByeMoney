using System.Reflection;
using System.Text.Json;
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
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Moq;

namespace ByeMoney.UnitTests;

public sealed class ShippingOriginSettingApiTests
{
    private static JsonElement Json(string raw)
    {
        using var doc = JsonDocument.Parse(raw);
        return doc.RootElement.Clone();
    }

    public static TheoryData<string, string> AllStrapiCourierLabels => new()
    {
        { "شرکت ملی پست", "IR_POST" },
        { "چاپار", "CHAPAR" },
        { "دکاپست", "DEKAPOST" },
        { "پست بار", "POSTBAR" },
        { "پستکس وان (بین‌شهری)", "POSTEX_EXPRESS" },
        { "پستکس وان (درون‌شهری و عادی)", "COREPOSTING" },
        { "باراکسپرس", "BAREXPRESS" }
    };

    public static TheoryData<string, string> AllStrapiServiceLabels => new()
    {
        { "پست پیشتاز", "EXPRESS" },
        { "پست ویژه", "PRIORITY" },
        { "پست اکسپرس", "POSTEXPRESS" },
        { "چاپار", "CHAPAR" },
        { "پست بار اکسپرس", "POSTBAR_EXPRESS" },
        { "پستکس وان - ویژه - بین شهری", "DGX_GOLD" },
        { "پستکس وان - اکسپرس", "DGX_STANDARD" },
        { "پستکس وان - سازمانی", "DGX_BUSINESS" },
        { "پستکس وان - ویژه - درون شهری", "COREPOSTING_GOLD" },
        { "پستکس وان - عادی", "COREPOSTING_CARD" },
        { "دکاپیشرو بین شهری", "DEKBETCITY" },
        { "دکاپیشرو درون شهری", "DEKINCITY" },
        { "دکابار بین شهری", "DEKBARBETCITY" },
        { "دکابار شهری", "DEKBARINCITY" },
        { "پست بار کیسه‌ای - دکابار (بین شهری)", "DEKBACHBETCITY" },
        { "پست بار کیسه‌ای - دکابار (درون شهری)", "DEKBACHINCITY" },
        { "باراکسپرس (ترمینال به درب)", "T2D" },
        { "باراکسپرس (ترمینال به ترمینال)", "T2T" }
    };

    [Fact]
    public void AdminShippingOriginsControllerExposesSettingsRoutesWithCoursesManagePolicy()
    {
        var controllerType = typeof(AdminShippingOriginsController);
        controllerType.GetCustomAttribute<AuthorizeAttribute>()!
            .Policy.Should().Be(PolicyNames.RequireCoursesManage);

        controllerType.GetMethod(nameof(AdminShippingOriginsController.GetSettings))!
            .GetCustomAttribute<HttpGetAttribute>()!
            .Template.Should().Be("{originId}/settings");

        controllerType.GetMethod(nameof(AdminShippingOriginsController.UpsertSettings))!
            .GetCustomAttribute<HttpPutAttribute>()!
            .Template.Should().Be("{originId}/settings");

        controllerType.GetMethod(nameof(AdminShippingOriginsController.ImportSettings))!
            .GetCustomAttribute<HttpPostAttribute>()!
            .Template.Should().Be("settings/import");
    }

    [Theory]
    [MemberData(nameof(AllStrapiCourierLabels))]
    public void ParserMapsAllRealStrapiCourierLabels(string persianLabel, string expectedCode)
    {
        ShippingOriginSettingParser.TryParseLegacyCourierCode(persianLabel, out var code)
            .Should().BeTrue();
        code.Should().Be(expectedCode);
    }

    [Theory]
    [MemberData(nameof(AllStrapiServiceLabels))]
    public void ParserMapsAllRealStrapiServiceLabels(string persianLabel, string expectedCode)
    {
        ShippingOriginSettingParser.TryParseLegacyServiceType(persianLabel, out var code)
            .Should().BeTrue();
        code.Should().Be(expectedCode);
    }

    [Theory]
    [InlineData("نرخ ثابت", ShippingCostMode.Fixed)]
    [InlineData("پستکس (استعلام آنلاین)", ShippingCostMode.Postex)]
    [InlineData("fixed", ShippingCostMode.Fixed)]
    [InlineData("postex", ShippingCostMode.Postex)]
    [InlineData("Fixed", ShippingCostMode.Fixed)]
    [InlineData("Postex", ShippingCostMode.Postex)]
    public void ParserMapsLegacyAndCanonicalCostModes(string raw, ShippingCostMode expected)
    {
        ShippingOriginSettingParser.TryParseLegacyCostMode(raw, out var mode).Should().BeTrue();
        mode.Should().Be(expected);
    }

    [Theory]
    [InlineData("دستی", ShippingPackagingMode.Manual)]
    [InlineData("پستکس", ShippingPackagingMode.Postex)]
    [InlineData("manual", ShippingPackagingMode.Manual)]
    [InlineData("postex", ShippingPackagingMode.Postex)]
    public void ParserMapsLegacyAndCanonicalPackagingModes(string raw, ShippingPackagingMode expected)
    {
        ShippingOriginSettingParser.TryParseLegacyPackagingMode(raw, out var mode).Should().BeTrue();
        mode.Should().Be(expected);
    }

    [Theory]
    [InlineData("جمع‌آوری توسط پیک", ShippingCollectionType.PickUp)]
    [InlineData("تحویل توسط خودمان", ShippingCollectionType.CourierDropOff)]
    [InlineData("تحویل در دفتر پستی", ShippingCollectionType.PostexDropOff)]
    [InlineData("pick_up", ShippingCollectionType.PickUp)]
    [InlineData("courier_drop_off", ShippingCollectionType.CourierDropOff)]
    [InlineData("postex_drop_off", ShippingCollectionType.PostexDropOff)]
    public void ParserMapsLegacyAndCanonicalCollectionTypes(string raw, ShippingCollectionType expected)
    {
        ShippingOriginSettingParser.TryParseLegacyCollectionType(raw, out var type).Should().BeTrue();
        type.Should().Be(expected);
    }

    [Fact]
    public void ParseLegacySourceAcceptsNumericStringsAndMaxExactIntegerWithoutRounding()
    {
        var source = new LegacyStrapiShippingSettingSource(
            CostMode: "نرخ ثابت",
            FixedAmountInNoor: Json("\"999999999999999999\""),
            FreeShippingThresholdInNoor: Json("\"0\""),
            PackagingMode: "پستکس",
            PackagingAmountInNoor: Json("12500"),
            CollectionType: "تحویل در دفتر پستی",
            CourierCode: "پستکس وان (بین‌شهری)",
            ServiceType: "پستکس وان - ویژه - بین شهری");

        ShippingOriginSettingParser.TryParseLegacySource(source, out var parsed, out var issues)
            .Should().BeTrue();
        issues.Should().BeEmpty();
        parsed!.CostMode.Should().Be(ShippingCostMode.Fixed);
        parsed.FixedAmountInNoor.Should().Be(999_999_999_999_999_999m);
        parsed.FreeShippingThresholdInNoor.Should().Be(0m);
        parsed.PackagingMode.Should().Be(ShippingPackagingMode.Postex);
        parsed.PackagingAmountInNoor.Should().Be(12_500m);
        parsed.CollectionType.Should().Be(ShippingCollectionType.PostexDropOff);
        parsed.CourierCode.Should().Be("POSTEX_EXPRESS");
        parsed.ServiceType.Should().Be("DGX_GOLD");
    }

    [Fact]
    public void ParseLegacySourceDistinguishesAbsentThresholdFromZero()
    {
        var nullThreshold = new LegacyStrapiShippingSettingSource(
            CostMode: "پستکس (استعلام آنلاین)",
            FixedAmountInNoor: null,
            FreeShippingThresholdInNoor: Json("null"),
            PackagingMode: "دستی",
            PackagingAmountInNoor: Json("\"0\""),
            CollectionType: "تحویل توسط خودمان",
            CourierCode: "شرکت ملی پست",
            ServiceType: "پست پیشتاز");

        ShippingOriginSettingParser.TryParseLegacySource(nullThreshold, out var parsedNull, out _)
            .Should().BeTrue();
        parsedNull!.FixedAmountInNoor.Should().BeNull();
        parsedNull.FreeShippingThresholdInNoor.Should().BeNull();
        parsedNull.PackagingAmountInNoor.Should().Be(0m);

        var blankThreshold = nullThreshold with { FreeShippingThresholdInNoor = Json("\"\"") };
        ShippingOriginSettingParser.TryParseLegacySource(blankThreshold, out var parsedBlank, out _)
            .Should().BeTrue();
        parsedBlank!.FreeShippingThresholdInNoor.Should().BeNull();

        var zeroThreshold = nullThreshold with { FreeShippingThresholdInNoor = Json("0") };
        ShippingOriginSettingParser.TryParseLegacySource(zeroThreshold, out var parsedZero, out _)
            .Should().BeTrue();
        parsedZero!.FreeShippingThresholdInNoor.Should().Be(0m);
    }

    [Fact]
    public void ParseLegacySourceRejectsBlankPackagingAndUnknownValuesWithoutDefaults()
    {
        var invalid = new LegacyStrapiShippingSettingSource(
            CostMode: "ناشناخته",
            FixedAmountInNoor: Json("12.5"),
            FreeShippingThresholdInNoor: Json("-1"),
            PackagingMode: "   ",
            PackagingAmountInNoor: Json("\"\""),
            CollectionType: "invalid_collection",
            CourierCode: "شرکت ناشناخته",
            ServiceType: "BAD-SERVICE");

        ShippingOriginSettingParser.TryParseLegacySource(invalid, out var parsed, out var issues)
            .Should().BeFalse();
        parsed.Should().BeNull();

        issues.Select(i => i.Code).Should().BeEquivalentTo([
            ShippingOriginSettingImportIssueCodes.InvalidCostMode,
            ShippingOriginSettingImportIssueCodes.InvalidFixedAmount,
            ShippingOriginSettingImportIssueCodes.InvalidFreeShippingThreshold,
            ShippingOriginSettingImportIssueCodes.MissingPackagingMode,
            ShippingOriginSettingImportIssueCodes.MissingPackagingAmount,
            ShippingOriginSettingImportIssueCodes.InvalidCollectionType,
            ShippingOriginSettingImportIssueCodes.InvalidCourierCode,
            ShippingOriginSettingImportIssueCodes.InvalidServiceType
        ]);
    }

    [Fact]
    public void ParseLegacySourceRejectsOverflowScientificBooleanAndFixedWithoutAmount()
    {
        var invalid = new LegacyStrapiShippingSettingSource(
            CostMode: "نرخ ثابت",
            FixedAmountInNoor: null,
            FreeShippingThresholdInNoor: Json("1e5"),
            PackagingMode: "دستی",
            PackagingAmountInNoor: Json("1000000000000000000"),
            CollectionType: "جمع‌آوری توسط پیک",
            CourierCode: "123",
            ServiceType: "");

        ShippingOriginSettingParser.TryParseLegacySource(invalid, out var parsed, out var issues)
            .Should().BeFalse();
        parsed.Should().BeNull();
        issues.Select(i => i.Code).Should().Contain([
            ShippingOriginSettingImportIssueCodes.FixedAmountRequired,
            ShippingOriginSettingImportIssueCodes.InvalidFreeShippingThreshold,
            ShippingOriginSettingImportIssueCodes.InvalidPackagingAmount,
            ShippingOriginSettingImportIssueCodes.InvalidCourierCode,
            ShippingOriginSettingImportIssueCodes.MissingServiceType
        ]);

        var boolAmount = new LegacyStrapiShippingSettingSource(
            CostMode: "postex",
            FixedAmountInNoor: Json("true"),
            FreeShippingThresholdInNoor: null,
            PackagingMode: "manual",
            PackagingAmountInNoor: Json("{}"),
            CollectionType: "pick_up",
            CourierCode: "IR_POST",
            ServiceType: "EXPRESS");

        ShippingOriginSettingParser.TryParseLegacySource(boolAmount, out _, out var boolIssues)
            .Should().BeFalse();
        boolIssues.Select(i => i.Code).Should().BeEquivalentTo([
            ShippingOriginSettingImportIssueCodes.InvalidFixedAmount,
            ShippingOriginSettingImportIssueCodes.InvalidPackagingAmount
        ]);
    }

    [Fact]
    public void UpsertValidatorValidatesAllModesAndRejectsNumericOrPersianEnums()
    {
        var validator = new UpsertShippingOriginSettingCommandValidator();

        var validFixedPostexPackaging = new UpsertShippingOriginSettingCommand(
            OriginId: "ramsar",
            CostMode: "Fixed",
            FixedAmountInNoor: 170_000m,
            FreeShippingThresholdInNoor: 0m,
            PackagingMode: "Postex",
            PackagingAmountInNoor: 0m,
            CollectionType: "courier_drop_off",
            CourierCode: "ir_post",
            ServiceType: "express");
        validator.Validate(validFixedPostexPackaging).IsValid.Should().BeTrue();

        var validPostexNulls = new UpsertShippingOriginSettingCommand(
            OriginId: "rasht",
            CostMode: "Postex",
            FixedAmountInNoor: null,
            FreeShippingThresholdInNoor: null,
            PackagingMode: "Manual",
            PackagingAmountInNoor: 20_000m,
            CollectionType: "postex_drop_off",
            CourierCode: "CHAPAR",
            ServiceType: "CHAPAR");
        validator.Validate(validPostexNulls).IsValid.Should().BeTrue();

        validator.Validate(validFixedPostexPackaging with { OriginId = "Bad_Slug" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { CostMode = "1" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { CostMode = "نرخ ثابت" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { FixedAmountInNoor = null }).IsValid.Should().BeFalse();
        validator.Validate(validPostexNulls with { FixedAmountInNoor = -1m }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { FixedAmountInNoor = 10.5m }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { FreeShippingThresholdInNoor = -1m }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { PackagingMode = "دستی" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { PackagingMode = "2" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { PackagingAmountInNoor = null }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { PackagingAmountInNoor = 1.1m }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { PackagingAmountInNoor = 1_000_000_000_000_000_000m }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { CollectionType = "PickUp" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { CourierCode = "BAD-COURIER" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { ServiceType = "   " }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { CourierCode = "CHAPAR", ServiceType = "EXPRESS" }).IsValid.Should().BeFalse();
        validator.Validate(validFixedPostexPackaging with { CourierCode = "NEW_CARRIER_2027", ServiceType = "CUSTOM_SVC" }).IsValid.Should().BeTrue();
    }

    [Fact]
    public void ParseLegacySourceRejectsIncompatibleCourierAndServicePair()
    {
        var source = new LegacyStrapiShippingSettingSource(
            CostMode: "پستکس (استعلام آنلاین)",
            FixedAmountInNoor: null,
            FreeShippingThresholdInNoor: null,
            PackagingMode: "دستی",
            PackagingAmountInNoor: Json("0"),
            CollectionType: "تحویل توسط خودمان",
            CourierCode: "چاپار",
            ServiceType: "پست پیشتاز");

        ShippingOriginSettingParser.TryParseLegacySource(source, out var parsed, out var issues)
            .Should().BeFalse();
        parsed.Should().BeNull();
        issues.Select(i => i.Code).Should().Equal(ShippingOriginSettingImportIssueCodes.IncompatibleCourierService);
    }

    [Fact]
    public void ImportValidatorRejectsNullSourceAndNullOriginIds()
    {
        var validator = new ImportShippingOriginSettingsCommandValidator();
        var validSource = new LegacyStrapiShippingSettingSource(
            "نرخ ثابت", Json("170000"), null, "دستی", Json("0"), "تحویل توسط خودمان", "شرکت ملی پست", "پست پیشتاز");

        validator.Validate(new ImportShippingOriginSettingsCommand(true, null!)).IsValid.Should().BeFalse();
        validator.Validate(new ImportShippingOriginSettingsCommand(true, validSource, ["ramsar", null!])).IsValid.Should().BeFalse();
        validator.Validate(new ImportShippingOriginSettingsCommand(true, validSource, ["ramsar"])).IsValid.Should().BeTrue();
        validator.Validate(new ImportShippingOriginSettingsCommand(true, validSource, null)).IsValid.Should().BeTrue();
    }

    [Fact]
    public async Task ImportServiceReturnsConcurrentChangeConflictWhenSaveDetectsDuplicateSetting()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var ramsar = ShippingOrigin.Create(ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north);

        var store = new Mock<IShippingOriginStore>();
        store.Setup(s => s.ExecuteMutationAsync(
                It.IsAny<Func<Task<Result<ImportShippingOriginSettingsReport>>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((Func<Task<Result<ImportShippingOriginSettingsReport>>> op, CancellationToken _) => op());
        store.Setup(s => s.GetRegionsForSellerAsync(FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync([north]);
        store.Setup(s => s.GetOriginsForSellerAsync(FinancialScope.TarheElahi, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([ramsar]);
        store.Setup(s => s.GetOriginSettingsByIdsAsync(It.IsAny<IReadOnlyCollection<ShippingOriginId>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<ShippingOriginId, ShippingOriginSetting>());
        store.Setup(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(ShippingOriginSaveResult.DuplicateOriginSetting);

        var source = new LegacyStrapiShippingSettingSource(
            "پستکس (استعلام آنلاین)", Json("170000"), null, "دستی", Json("0"), "تحویل توسط خودمان", "شرکت ملی پست", "پست پیشتاز");

        var service = new ShippingOriginSettingImportService(store.Object);
        var result = await service.ImportAsync(dryRun: false, source: source, originIds: null, ct: CancellationToken.None);

        result.IsSuccess.Should().BeFalse();
        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(ShippingOriginErrorCodes.ConcurrentChange);
    }

    [Fact]
    public async Task ImportServiceSkipsWriteTransactionWhenSourceIsInvalid()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var ramsar = ShippingOrigin.Create(ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north);

        var store = new Mock<IShippingOriginStore>();
        store.Setup(s => s.GetRegionsForSellerAsync(FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync([north]);
        store.Setup(s => s.GetOriginsForSellerAsync(FinancialScope.TarheElahi, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([ramsar]);
        store.Setup(s => s.GetOriginSettingsByIdsAsync(It.IsAny<IReadOnlyCollection<ShippingOriginId>>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Dictionary<ShippingOriginId, ShippingOriginSetting>());

        var invalidSource = new LegacyStrapiShippingSettingSource(
            "نامعتبر", Json("170000"), null, "دستی", Json("0"), "تحویل توسط خودمان", "شرکت ملی پست", "پست پیشتاز");

        var service = new ShippingOriginSettingImportService(store.Object);
        var result = await service.ImportAsync(dryRun: false, source: invalidSource, originIds: null, ct: CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value!.SourceIsValid.Should().BeFalse();
        result.Value.ResolvedSource.Should().BeNull();
        result.Value.SkippedInvalidCount.Should().Be(1);
        result.Value.Items.Single().Action.Should().Be(ShippingOriginSettingImportActions.SkippedInvalid);
        result.Value.Items.Single().Issues.Single().Code.Should().Be(ShippingOriginSettingImportIssueCodes.SourceInvalid);

        store.Verify(
            s => s.ExecuteMutationAsync(
                It.IsAny<Func<Task<Result<ImportShippingOriginSettingsReport>>>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
        store.Verify(s => s.AddOriginSetting(It.IsAny<ShippingOriginSetting>()), Times.Never);
        store.Verify(s => s.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ListAdminShippingOriginsQueriesHasSettingsOnceWithoutNPlusOne()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var sender = ShippingSenderProfile.Create(
            "علی", "رضایی", "09111234567", "01155223344",
            "رامسر، خیابان شهید مطهری، پلاک ۱۰", 573, "رامسر");

        var activeWithoutSettings = ShippingOrigin.Create(
            ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north, sender, isActive: true);
        var inactiveWithSettings = ShippingOrigin.Create(
            ShippingOriginId.New(), "rasht", FinancialScope.TarheElahi, "رشت", north, isActive: false);
        var activeWithSettings = ShippingOrigin.Create(
            ShippingOriginId.New(), "lahijan", FinancialScope.TarheElahi, "لاهیجان", north, sender, isActive: true);

        var store = new Mock<IShippingOriginStore>();
        store.Setup(s => s.GetRegionsForSellerAsync(FinancialScope.TarheElahi, It.IsAny<CancellationToken>()))
            .ReturnsAsync([north]);
        store.Setup(s => s.GetOriginsForSellerAsync(FinancialScope.TarheElahi, null, null, It.IsAny<CancellationToken>()))
            .ReturnsAsync([activeWithoutSettings, inactiveWithSettings, activeWithSettings]);
        store.Setup(s => s.GetOriginIdsWithSettingsAsync(
                It.IsAny<IReadOnlyCollection<ShippingOriginId>>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HashSet<ShippingOriginId> { inactiveWithSettings.Id, activeWithSettings.Id });

        var geo = new Mock<ByeMoney.Application.Modules.Geography.Interfaces.IGeographyStore>();
        var handler = new ListAdminShippingOriginsQueryHandler(store.Object, geo.Object);
        var list = await handler.Handle(new ListAdminShippingOriginsQuery(), CancellationToken.None);

        list.Should().HaveCount(3);
        list.Single(x => x.OriginId == "ramsar").HasSettings.Should().BeFalse();
        list.Single(x => x.OriginId == "ramsar").IsActive.Should().BeTrue();
        list.Single(x => x.OriginId == "rasht").HasSettings.Should().BeTrue();
        list.Single(x => x.OriginId == "rasht").IsActive.Should().BeFalse();
        list.Single(x => x.OriginId == "lahijan").HasSettings.Should().BeTrue();
        list.Single(x => x.OriginId == "lahijan").IsActive.Should().BeTrue();

        store.Verify(
            s => s.GetOriginIdsWithSettingsAsync(
                It.Is<IReadOnlyCollection<ShippingOriginId>>(ids => ids.Count == 3),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
}
