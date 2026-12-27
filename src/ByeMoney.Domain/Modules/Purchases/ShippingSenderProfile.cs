using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Geography;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// اطلاعات فرستندهٔ موردنیاز پستکس به‌صورت Value Object متعلق به مبدأ ارسال.
/// شامل فیلدهای تماس و نشانی مبدأ است و فیلدهای آزمون دستی یا کلید اتصال را نگه نمی‌دارد.
/// </summary>
public sealed record ShippingSenderProfile
{
    public const string SampleMobileNo = "09120000000";
    public const string SampleTelephoneNo = "02100000000";
    public const string SampleAddressRamsar = "رامسر";
    public const string SampleAddressTabriz = "تبریز";

    public const int NameMaxLength = 100;
    public const int PhoneMaxLength = 20;
    public const int CompanyNameMaxLength = 200;
    public const int NationalCodeMaxLength = 20;
    public const int AddressMaxLength = 1000;
    public const int CityNameMaxLength = 100;
    public const int PostCodeMaxLength = 20;

    public string FirstName { get; private set; } = null!;
    public string LastName { get; private set; } = null!;
    public string MobileNo { get; private set; } = null!;
    public string TelephoneNo { get; private set; } = null!;
    public string? CompanyName { get; private set; }
    public string? NationalCode { get; private set; }
    public string Address { get; private set; } = null!;
    public int CityId { get; private set; }
    public string CityName { get; private set; } = null!;
    public CityId? InternalCityId { get; private set; }
    public string? PostCode { get; private set; }
    public double? Lat { get; private set; }
    public double? Lon { get; private set; }

    public bool HasPickupCoordinates =>
        Lat is >= -90 and <= 90 &&
        Lon is >= -180 and <= 180;

    public bool IsSample() => IsSample(MobileNo, TelephoneNo, Address, CityName);

    public static bool IsSample(string? mobileNo, string? telephoneNo, string? address, string? cityName)
    {
        var trimmedAddress = address?.Trim();
        var trimmedCity = cityName?.Trim();

        return string.Equals(mobileNo?.Trim(), SampleMobileNo, StringComparison.Ordinal) ||
            string.Equals(telephoneNo?.Trim(), SampleTelephoneNo, StringComparison.Ordinal) ||
            (!string.IsNullOrEmpty(trimmedAddress) &&
                (trimmedAddress is SampleAddressRamsar or SampleAddressTabriz ||
                 string.Equals(trimmedAddress, trimmedCity, StringComparison.Ordinal)));
    }

    private ShippingSenderProfile() { }

    public static ShippingSenderProfile Create(
        string firstName,
        string lastName,
        string mobileNo,
        string telephoneNo,
        string address,
        int cityId,
        string cityName,
        string? companyName = null,
        string? nationalCode = null,
        string? postCode = null,
        double? lat = null,
        double? lon = null,
        CityId? internalCityId = null)
    {
        if (cityId < 1)
        {
            throw new DomainException(DomainErrors.ShippingSenderProfile_InvalidCityId);
        }

        if (internalCityId.HasValue && internalCityId.Value.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.ShippingSenderProfile_InvalidCityId);
        }

        ValidateCoordinates(lat, lon);

        return new ShippingSenderProfile
        {
            FirstName = RequireText(firstName, NameMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            LastName = RequireText(lastName, NameMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            MobileNo = RequireText(mobileNo, PhoneMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            TelephoneNo = RequireText(telephoneNo, PhoneMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            CompanyName = NormalizeOptionalText(companyName, CompanyNameMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            NationalCode = NormalizeOptionalText(nationalCode, NationalCodeMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            Address = RequireText(address, AddressMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            CityId = cityId,
            CityName = RequireText(cityName, CityNameMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            InternalCityId = internalCityId,
            PostCode = NormalizeOptionalText(postCode, PostCodeMaxLength, DomainErrors.ShippingSenderProfile_InvalidField),
            Lat = lat,
            Lon = lon
        };
    }

    private static string RequireText(string? value, int maxLength, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException(errorMessage);
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new DomainException(errorMessage);
        }

        return trimmed;
    }

    private static string? NormalizeOptionalText(string? value, int maxLength, string errorMessage)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new DomainException(errorMessage);
        }

        return trimmed;
    }

    private static void ValidateCoordinates(double? lat, double? lon)
    {
        if (lat.HasValue != lon.HasValue)
        {
            throw new DomainException(DomainErrors.ShippingSenderProfile_InvalidCoordinates);
        }

        if (!lat.HasValue)
        {
            return;
        }

        if (!double.IsFinite(lat.Value) ||
            !double.IsFinite(lon!.Value) ||
            lat.Value < -90 ||
            lat.Value > 90 ||
            lon.Value < -180 ||
            lon.Value > 180)
        {
            throw new DomainException(DomainErrors.ShippingSenderProfile_InvalidCoordinates);
        }
    }
}
