using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Constants;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

public static class ShippingSenderProfileInspector
{
    public const string SampleMobileNo = ShippingSenderProfile.SampleMobileNo;
    public const string SampleTelephoneNo = ShippingSenderProfile.SampleTelephoneNo;

    public static bool IsSampleProfile(ShippingSenderProfile? profile) =>
        profile?.IsSample() == true;

    public static bool IsSampleProfile(
        string? mobileNo,
        string? telephoneNo,
        string? address,
        string? cityName) =>
        ShippingSenderProfile.IsSample(mobileNo, telephoneNo, address, cityName);

    public static ShippingSenderProfile ToDomain(ShippingSenderProfileDto dto) =>
        ShippingSenderProfile.Create(
            firstName: dto.FirstName,
            lastName: dto.LastName,
            mobileNo: dto.MobileNo,
            telephoneNo: dto.TelephoneNo,
            address: dto.Address,
            cityId: dto.CityId,
            cityName: dto.CityName,
            companyName: dto.CompanyName,
            nationalCode: dto.NationalCode,
            postCode: dto.PostCode,
            lat: dto.Lat,
            lon: dto.Lon);

    public static ShippingSenderProfileDto? ToDto(ShippingSenderProfile? profile)
    {
        if (profile is null)
        {
            return null;
        }

        return new ShippingSenderProfileDto(
            FirstName: profile.FirstName,
            LastName: profile.LastName,
            MobileNo: profile.MobileNo,
            TelephoneNo: profile.TelephoneNo,
            CompanyName: profile.CompanyName,
            NationalCode: profile.NationalCode,
            Address: profile.Address,
            CityId: profile.CityId,
            CityName: profile.CityName,
            PostCode: profile.PostCode,
            Lat: profile.Lat,
            Lon: profile.Lon);
    }

    public static bool TryBuildFromLegacy(
        LegacyPostexSenderData data,
        out ShippingSenderProfile? profile,
        out List<ImportIssueDto> issues)
    {
        profile = null;
        issues = [];

        CheckRequiredText(data.FirstName, ShippingSenderProfile.NameMaxLength, "firstName", issues);
        CheckRequiredText(data.LastName, ShippingSenderProfile.NameMaxLength, "lastName", issues);
        CheckRequiredText(data.MobileNo, ShippingSenderProfile.PhoneMaxLength, "mobileNo", issues);
        CheckRequiredText(data.TelephoneNo, ShippingSenderProfile.PhoneMaxLength, "telephoneNo", issues);
        CheckRequiredText(data.Address, ShippingSenderProfile.AddressMaxLength, "address", issues);
        CheckRequiredText(data.CityName, ShippingSenderProfile.CityNameMaxLength, "cityName", issues);

        CheckOptionalText(data.CompanyName, ShippingSenderProfile.CompanyNameMaxLength, "companyName", issues);
        CheckOptionalText(data.NationalCode, ShippingSenderProfile.NationalCodeMaxLength, "nationalCode", issues);
        CheckOptionalText(data.PostCode, ShippingSenderProfile.PostCodeMaxLength, "postCode", issues);

        if (data.CityId is null || data.CityId.Value < 1)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.InvalidSenderCityId,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_SenderCityIdInvalid));
        }

        if (!AreCoordinatesValid(data.Lat, data.Lon))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.InvalidSenderCoordinates,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_SenderCoordinatesInvalid));
        }

        if (issues.Count > 0)
        {
            return false;
        }

        if (IsSampleProfile(data.MobileNo, data.TelephoneNo, data.Address, data.CityName))
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.SampleSenderProfile,
                ShippingOriginImportSeverities.Error,
                ApplicationErrors.ShippingOrigin_SenderSampleProfile));
            return false;
        }

        if (!data.Lat.HasValue)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.MissingPickupCoordinates,
                ShippingOriginImportSeverities.Warning,
                ApplicationErrors.ShippingOrigin_ImportMissingPickupCoordinates));
        }

        profile = ShippingSenderProfile.Create(
            firstName: data.FirstName!,
            lastName: data.LastName!,
            mobileNo: data.MobileNo!,
            telephoneNo: data.TelephoneNo!,
            address: data.Address!,
            cityId: data.CityId!.Value,
            cityName: data.CityName!,
            companyName: data.CompanyName,
            nationalCode: data.NationalCode,
            postCode: data.PostCode,
            lat: data.Lat,
            lon: data.Lon);

        return true;
    }

    public static bool AreCoordinatesValid(double? lat, double? lon)
    {
        if (lat.HasValue != lon.HasValue)
        {
            return false;
        }

        if (!lat.HasValue)
        {
            return true;
        }

        return double.IsFinite(lat.Value) &&
            double.IsFinite(lon!.Value) &&
            lat.Value >= -90 &&
            lat.Value <= 90 &&
            lon.Value >= -180 &&
            lon.Value <= 180;
    }

    private static void CheckRequiredText(
        string? value,
        int maxLength,
        string fieldName,
        List<ImportIssueDto> issues)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Trim().Length > maxLength)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.IncompleteSenderProfile,
                ShippingOriginImportSeverities.Error,
                string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, fieldName)));
        }
    }

    private static void CheckOptionalText(
        string? value,
        int maxLength,
        string fieldName,
        List<ImportIssueDto> issues)
    {
        if (!string.IsNullOrWhiteSpace(value) && value.Trim().Length > maxLength)
        {
            issues.Add(new ImportIssueDto(
                ShippingOriginImportIssueCodes.IncompleteSenderProfile,
                ShippingOriginImportSeverities.Error,
                string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, fieldName)));
        }
    }
}
