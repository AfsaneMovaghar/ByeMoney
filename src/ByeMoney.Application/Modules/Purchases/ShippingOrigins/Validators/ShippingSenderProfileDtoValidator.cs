using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Purchases;
using FluentValidation;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Validators;

public sealed class ShippingSenderProfileDtoValidator : AbstractValidator<ShippingSenderProfileDto>
{
    public ShippingSenderProfileDtoValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.FirstName)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.NameMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "firstName"));

        RuleFor(x => x.LastName)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.NameMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "lastName"));

        RuleFor(x => x.MobileNo)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.PhoneMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "mobileNo"));

        RuleFor(x => x.TelephoneNo)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.PhoneMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "telephoneNo"));

        RuleFor(x => x.CompanyName)
            .MaximumLength(ShippingSenderProfile.CompanyNameMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.CompanyName))
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "companyName"));

        RuleFor(x => x.NationalCode)
            .MaximumLength(ShippingSenderProfile.NationalCodeMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.NationalCode))
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "nationalCode"));

        RuleFor(x => x.Address)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.AddressMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "address"));

        RuleFor(x => x.CityId)
            .GreaterThanOrEqualTo(1)
            .WithMessage(ApplicationErrors.ShippingOrigin_SenderCityIdInvalid);

        RuleFor(x => x.CityName)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.CityNameMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "cityName"));

        RuleFor(x => x.PostCode)
            .MaximumLength(ShippingSenderProfile.PostCodeMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.PostCode))
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "postCode"));

        RuleFor(x => x)
            .Must(x => ShippingSenderProfileInspector.AreCoordinatesValid(x.Lat, x.Lon))
            .WithMessage(ApplicationErrors.ShippingOrigin_SenderCoordinatesInvalid);
    }
}

public sealed class UpsertShippingSenderProfileDtoValidator : AbstractValidator<UpsertShippingSenderProfileDto>
{
    public UpsertShippingSenderProfileDtoValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;

        RuleFor(x => x.FirstName)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.NameMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "firstName"));

        RuleFor(x => x.LastName)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.NameMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "lastName"));

        RuleFor(x => x.MobileNo)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.PhoneMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "mobileNo"));

        RuleFor(x => x.TelephoneNo)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.PhoneMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "telephoneNo"));

        RuleFor(x => x.CompanyName)
            .MaximumLength(ShippingSenderProfile.CompanyNameMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.CompanyName))
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "companyName"));

        RuleFor(x => x.NationalCode)
            .MaximumLength(ShippingSenderProfile.NationalCodeMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.NationalCode))
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "nationalCode"));

        RuleFor(x => x.Address)
            .NotEmpty()
            .MaximumLength(ShippingSenderProfile.AddressMaxLength)
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "address"));

        RuleFor(x => x.ProvinceId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_SenderProvinceIdInvalid);

        RuleFor(x => x.InternalCityId)
            .NotEmpty()
            .WithMessage(ApplicationErrors.ShippingOrigin_SenderInternalCityIdInvalid);

        RuleFor(x => x.PostCode)
            .MaximumLength(ShippingSenderProfile.PostCodeMaxLength)
            .When(x => !string.IsNullOrWhiteSpace(x.PostCode))
            .WithMessage(string.Format(ApplicationErrors.ShippingOrigin_SenderFieldInvalid, "postCode"));

        RuleFor(x => x)
            .Must(x => ShippingSenderProfileInspector.AreCoordinatesValid(x.Lat, x.Lon))
            .WithMessage(ApplicationErrors.ShippingOrigin_SenderCoordinatesInvalid);
    }
}
