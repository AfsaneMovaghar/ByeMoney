using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using FluentAssertions;

namespace ByeMoney.UnitTests;

public sealed class ShippingRegionAndOriginTests
{
    private static ShippingSenderProfile CreateValidSender(
        string? companyName = "شرکت خاک تا افلاک",
        string? nationalCode = "0012345678",
        string? postCode = "4691712345",
        double? lat = 36.9169,
        double? lon = 50.6584) =>
        ShippingSenderProfile.Create(
            firstName: " علی ",
            lastName: " رضایی ",
            mobileNo: " 09123456789 ",
            telephoneNo: " 01155223344 ",
            address: " رامسر، خیابان اصلی، پلاک ۱۲ ",
            cityId: 573,
            cityName: " رامسر ",
            companyName: companyName,
            nationalCode: nationalCode,
            postCode: postCode,
            lat: lat,
            lon: lon);

    [Fact]
    public void RegionAllowsArbitrarySlugAndUpdatesDisplayNameWithoutChangingIdentity()
    {
        var id = ShippingRegionId.New();
        var region = ShippingRegion.Create(id, FinancialScope.BuyMoney, "central-hub", " مرکز ");

        region.Id.Should().Be(id);
        region.SellerId.Should().Be(FinancialScope.BuyMoney);
        region.Code.Should().Be("central-hub");
        region.DisplayName.Should().Be("مرکز");
        region.IsActive.Should().BeTrue();

        region.UpdateDisplayName("هاب مرکزی");
        region.Deactivate();
        region.Activate();

        region.Id.Should().Be(id);
        region.Code.Should().Be("central-hub");
        region.SellerId.Should().Be(FinancialScope.BuyMoney);
        region.DisplayName.Should().Be("هاب مرکزی");
        region.IsActive.Should().BeTrue();
        region.UpdatedAt.Should().NotBeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ramsar")]
    [InlineData("bad_slug")]
    [InlineData("-ramsar")]
    [InlineData("ramsar-")]
    [InlineData("ram--sar")]
    [InlineData("رامسر")]
    public void RegionAndOriginRejectInvalidSlugFormats(string badSlug)
    {
        var actRegion = () => ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, badSlug, "شمال");
        var region = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var actOrigin = () => ShippingOrigin.Create(ShippingOriginId.New(), badSlug, FinancialScope.TarheElahi, "رامسر", region);

        actRegion.Should().Throw<DomainException>();
        actOrigin.Should().Throw<DomainException>();
    }

    [Fact]
    public void RegionRejectsEmptyIdInvalidSellerAndBlankOrOversizedDisplayName()
    {
        var emptyId = () => ShippingRegion.Create(ShippingRegionId.Empty, FinancialScope.TarheElahi, "north", "شمال");
        var badSeller = () => ShippingRegion.Create(ShippingRegionId.New(), "OTHER", "north", "شمال");
        var blankName = () => ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", " ");
        var longName = () => ShippingRegion.Create(
            ShippingRegionId.New(),
            FinancialScope.TarheElahi,
            "north",
            new string('a', ShippingRegion.DisplayNameMaxLength + 1));

        emptyId.Should().Throw<DomainException>();
        badSeller.Should().Throw<DomainException>();
        blankName.Should().Throw<DomainException>();
        longName.Should().Throw<DomainException>();
    }

    [Fact]
    public void SenderProfileNormalizesValidFieldsAndUsesValueEquality()
    {
        var first = CreateValidSender(companyName: "  ", nationalCode: "", postCode: null, lat: null, lon: null);
        var second = ShippingSenderProfile.Create(
            "علی",
            "رضایی",
            "09123456789",
            "01155223344",
            "رامسر، خیابان اصلی، پلاک ۱۲",
            573,
            "رامسر");

        first.Should().Be(second);
        first.CompanyName.Should().BeNull();
        first.NationalCode.Should().BeNull();
        first.PostCode.Should().BeNull();
        first.HasPickupCoordinates.Should().BeFalse();

        var withCoords = CreateValidSender();
        withCoords.HasPickupCoordinates.Should().BeTrue();
    }

    [Theory]
    [InlineData(0, 36.9, 50.6)]
    [InlineData(-5, null, null)]
    [InlineData(573, 36.9, null)]
    [InlineData(573, null, 50.6)]
    [InlineData(573, 91.0, 50.6)]
    [InlineData(573, -91.0, 50.6)]
    [InlineData(573, 36.9, 181.0)]
    [InlineData(573, 36.9, -181.0)]
    [InlineData(573, double.NaN, 50.6)]
    [InlineData(573, 36.9, double.PositiveInfinity)]
    public void SenderProfileRejectsInvalidCityIdOrCoordinates(int cityId, double? lat, double? lon)
    {
        var act = () => ShippingSenderProfile.Create(
            "علی",
            "رضایی",
            "09123456789",
            "01155223344",
            "آدرس کامل",
            cityId,
            "رامسر",
            lat: lat,
            lon: lon);

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void OriginRequiresRegionForCurrentStoreButAllowsNullForFutureSeller()
    {
        var currentWithoutRegion = () => ShippingOrigin.Create(
            ShippingOriginId.New(),
            "ramsar",
            FinancialScope.TarheElahi,
            "رامسر",
            region: null);
        currentWithoutRegion.Should().Throw<DomainException>();

        var futureOrigin = ShippingOrigin.Create(
            ShippingOriginId.New(),
            "tehran-main",
            FinancialScope.BuyMoney,
            "تهران مرکزی",
            region: null,
            senderProfile: CreateValidSender());
        futureOrigin.RegionId.Should().BeNull();
        futureOrigin.SellerId.Should().Be(FinancialScope.BuyMoney);
        futureOrigin.HasSenderProfile.Should().BeTrue();

        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var currentOrigin = ShippingOrigin.Create(ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north);
        var removeRegion = () => currentOrigin.AssignRegion(null);
        removeRegion.Should().Throw<DomainException>();
    }

    [Fact]
    public void OriginRejectsRegionFromDifferentOwnerAndAllowsMultipleOriginsInSameRegion()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var otherSellerRegion = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.BuyMoney, "north", "شمال بای‌مانی");

        var createMismatch = () => ShippingOrigin.Create(
            ShippingOriginId.New(),
            "ramsar",
            FinancialScope.TarheElahi,
            "رامسر",
            otherSellerRegion);
        createMismatch.Should().Throw<DomainException>();

        var ramsar = ShippingOrigin.Create(ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "رامسر", north);
        var rasht = ShippingOrigin.Create(ShippingOriginId.New(), "rasht", FinancialScope.TarheElahi, "رشت", north);

        ramsar.RegionId.Should().Be(north.Id);
        rasht.RegionId.Should().Be(north.Id);

        var reassignMismatch = () => ramsar.AssignRegion(otherSellerRegion);
        reassignMismatch.Should().Throw<DomainException>();
        ramsar.RegionId.Should().Be(north.Id);
    }

    [Fact]
    public void ActiveOriginRequiresNonSampleSenderAndMatchingActiveRegion()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "North");
        var inactive = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "east", "East", false);
        var sender = CreateValidSender();
        var sample = ShippingSenderProfile.Create("First", "Last", ShippingSenderProfile.SampleMobileNo,
            "02112345678", "Complete address", 1, "City");

        var missingSender = () => ShippingOrigin.Create(
            ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "Ramsar", north, isActive: true);
        missingSender.Should().Throw<DomainException>();

        var draft = ShippingOrigin.Create(ShippingOriginId.New(), "ramsar", FinancialScope.TarheElahi, "Ramsar", north);
        draft.IsActive.Should().BeFalse();
        var activateMissing = () => draft.Activate(north);
        activateMissing.Should().Throw<DomainException>();
        draft.UpdateSenderProfile(sample);
        var activateSample = () => draft.Activate(north);
        activateSample.Should().Throw<DomainException>();
        draft.UpdateSenderProfile(sender);
        var activateWrongRegion = () => draft.Activate(inactive);
        activateWrongRegion.Should().Throw<DomainException>();
        draft.Activate(north);
        var clearSender = () => draft.UpdateSenderProfile(null);
        clearSender.Should().Throw<DomainException>();
        var replaceWithSample = () => draft.UpdateSenderProfile(sample);
        replaceWithSample.Should().Throw<DomainException>();
        var moveToInactive = () => draft.AssignRegion(inactive);
        moveToInactive.Should().Throw<DomainException>();
        draft.IsActive.Should().BeTrue();
        draft.SenderProfile.Should().Be(sender);
        draft.RegionId.Should().Be(north.Id);
    }

    [Fact]
    public void UpdatingOriginTitleRegionOrSenderPreservesOriginId()
    {
        var north = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "north", "شمال");
        var east = ShippingRegion.Create(ShippingRegionId.New(), FinancialScope.TarheElahi, "east", "شرق");
        var id = ShippingOriginId.New();

        var origin = ShippingOrigin.Create(id, "ramsar", FinancialScope.TarheElahi, "رامسر", north);
        origin.UpdateDisplayName("انبار ساحلی رامسر");
        origin.AssignRegion(east);
        origin.UpdateSenderProfile(CreateValidSender());
        origin.Deactivate();

        origin.Id.Should().Be(id);
        origin.OriginId.Should().Be("ramsar");
        origin.SellerId.Should().Be(FinancialScope.TarheElahi);
        origin.DisplayName.Should().Be("انبار ساحلی رامسر");
        origin.RegionId.Should().Be(east.Id);
        origin.HasSenderProfile.Should().BeTrue();
        origin.IsActive.Should().BeFalse();
    }
}
