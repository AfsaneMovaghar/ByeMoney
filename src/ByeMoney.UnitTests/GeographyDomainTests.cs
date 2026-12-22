using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Resources;
using FluentAssertions;

namespace ByeMoney.UnitTests;

public sealed class GeographyDomainTests
{
    [Fact]
    public void ProvinceCreate_TrimsName_SetsTimestamps_AndPreservesIndependentId()
    {
        var id = ProvinceId.New();
        var before = DateTime.UtcNow;

        var province = Province.Create(id, "  مازندران  ", 27);

        var after = DateTime.UtcNow;
        province.Id.Should().Be(id);
        province.Name.Should().Be("مازندران");
        province.PostexCode.Should().Be(27);
        province.CreatedAtUtc.Should().BeOnOrAfter(before).And.BeOnOrBefore(after);
        province.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void ProvinceCreate_RejectsEmptyId()
    {
        var act = () => Province.Create(ProvinceId.Empty, "تهران", 1);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.Province_InvalidId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ProvinceCreate_RejectsBlankName(string? name)
    {
        var act = () => Province.Create(ProvinceId.New(), name!, 1);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.Province_NameRequired);
    }

    [Fact]
    public void ProvinceCreate_RejectsNameLongerThanMaxLength()
    {
        var tooLong = new string('ا', Province.NameMaxLength + 1);

        var act = () => Province.Create(ProvinceId.New(), tooLong, 1);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.Province_NameTooLong);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void ProvinceCreate_RejectsNonPositivePostexCode(int postexCode)
    {
        var act = () => Province.Create(ProvinceId.New(), "تهران", postexCode);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.Province_InvalidPostexCode);
    }

    [Fact]
    public void ProvinceUpdateName_PreservesIdAndPostexCode_AndUpdatesTimestampOnlyWhenChanged()
    {
        var id = ProvinceId.New();
        var province = Province.Create(id, "فارس", 17);

        province.UpdateName("  فارس  ");
        province.UpdatedAt.Should().BeNull();
        province.Name.Should().Be("فارس");

        province.UpdateName("  استان فارس  ");
        var firstUpdatedAt = province.UpdatedAt;
        province.Id.Should().Be(id);
        province.PostexCode.Should().Be(17);
        province.Name.Should().Be("استان فارس");
        firstUpdatedAt.Should().NotBeNull();

        province.UpdateName("استان فارس");
        province.UpdatedAt.Should().Be(firstUpdatedAt);
    }

    [Fact]
    public void ProvinceUpdateName_RejectsInvalidNameWithoutMutatingState()
    {
        var province = Province.Create(ProvinceId.New(), "گیلان", 25);

        var blankAct = () => province.UpdateName("   ");
        var tooLongAct = () => province.UpdateName(new string('ب', Province.NameMaxLength + 1));

        blankAct.Should().Throw<DomainException>().WithMessage(DomainErrors.Province_NameRequired);
        tooLongAct.Should().Throw<DomainException>().WithMessage(DomainErrors.Province_NameTooLong);
        province.Name.Should().Be("گیلان");
        province.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void CityCreate_TrimsName_SetsTimestamps_AndPreservesIndependentId()
    {
        var id = CityId.New();
        var provinceId = ProvinceId.New();
        var before = DateTime.UtcNow;

        var city = City.Create(id, provinceId, "  رامسر  ", 573);

        var after = DateTime.UtcNow;
        city.Id.Should().Be(id);
        city.ProvinceId.Should().Be(provinceId);
        city.Name.Should().Be("رامسر");
        city.PostexCode.Should().Be(573);
        city.CreatedAtUtc.Should().BeOnOrAfter(before).And.BeOnOrBefore(after);
        city.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void CityCreate_RejectsEmptyId()
    {
        var act = () => City.Create(CityId.Empty, ProvinceId.New(), "رامسر", 573);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.City_InvalidId);
    }

    [Fact]
    public void CityCreate_RejectsEmptyProvinceId()
    {
        var act = () => City.Create(CityId.New(), ProvinceId.Empty, "رامسر", 573);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.City_InvalidProvinceId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void CityCreate_RejectsBlankName(string? name)
    {
        var act = () => City.Create(CityId.New(), ProvinceId.New(), name!, 573);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.City_NameRequired);
    }

    [Fact]
    public void CityCreate_RejectsNameLongerThanMaxLength()
    {
        var tooLong = new string('ت', City.NameMaxLength + 1);

        var act = () => City.Create(CityId.New(), ProvinceId.New(), tooLong, 573);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.City_NameTooLong);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void CityCreate_RejectsNonPositivePostexCode(int postexCode)
    {
        var act = () => City.Create(CityId.New(), ProvinceId.New(), "رامسر", postexCode);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.City_InvalidPostexCode);
    }

    [Fact]
    public void CityUpdateName_PreservesIdProvinceIdAndPostexCode_AndUpdatesTimestampOnlyWhenChanged()
    {
        var id = CityId.New();
        var provinceId = ProvinceId.New();
        var city = City.Create(id, provinceId, "بجستان", 215);

        city.UpdateName("  بجستان  ");
        city.UpdatedAt.Should().BeNull();

        city.UpdateName("  شهر بجستان  ");
        var firstUpdatedAt = city.UpdatedAt;
        city.Id.Should().Be(id);
        city.ProvinceId.Should().Be(provinceId);
        city.PostexCode.Should().Be(215);
        city.Name.Should().Be("شهر بجستان");
        firstUpdatedAt.Should().NotBeNull();

        city.UpdateName("شهر بجستان");
        city.UpdatedAt.Should().Be(firstUpdatedAt);
    }

    [Fact]
    public void CityUpdateName_RejectsInvalidNameWithoutMutatingState()
    {
        var city = City.Create(CityId.New(), ProvinceId.New(), "رشت", 401);

        var blankAct = () => city.UpdateName("");
        var tooLongAct = () => city.UpdateName(new string('ر', City.NameMaxLength + 1));

        blankAct.Should().Throw<DomainException>().WithMessage(DomainErrors.City_NameRequired);
        tooLongAct.Should().Throw<DomainException>().WithMessage(DomainErrors.City_NameTooLong);
        city.Name.Should().Be("رشت");
        city.UpdatedAt.Should().BeNull();
    }

    [Fact]
    public void EntitiesDoNotExposeSettersForPostexCodeOrCityProvinceId()
    {
        typeof(Province).GetProperty(nameof(Province.PostexCode))!.SetMethod!.IsPublic.Should().BeFalse();
        typeof(Province).GetProperty(nameof(Province.Id))!.SetMethod!.IsPublic.Should().BeFalse();
        typeof(City).GetProperty(nameof(City.PostexCode))!.SetMethod!.IsPublic.Should().BeFalse();
        typeof(City).GetProperty(nameof(City.ProvinceId))!.SetMethod!.IsPublic.Should().BeFalse();
        typeof(City).GetProperty(nameof(City.Id))!.SetMethod!.IsPublic.Should().BeFalse();
    }
}
