using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Geography;

/// <summary>
/// شهر به‌عنوان مرجع جغرافیایی عمومی و مستقل از مبدأ/منطقه ارسال.
/// هر شهر دقیقاً به یک استان وابسته است و شناسهٔ داخلی آن مستقل از <see cref="PostexCode"/> است.
/// </summary>
public sealed class City : BaseEntity<CityId>
{
    public const int NameMaxLength = 100;

    public ProvinceId ProvinceId { get; private set; }
    public string Name { get; private set; } = null!;
    public int PostexCode { get; private set; }

    private City() { }

    public static City Create(CityId id, ProvinceId provinceId, string name, int postexCode)
    {
        if (id.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.City_InvalidId);
        }

        if (provinceId.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.City_InvalidProvinceId);
        }

        if (postexCode < 1)
        {
            throw new DomainException(DomainErrors.City_InvalidPostexCode);
        }

        var normalizedName = NormalizeName(name);

        return new City
        {
            Id = id,
            ProvinceId = provinceId,
            Name = normalizedName,
            PostexCode = postexCode
        };
    }

    /// <summary>
    /// تغییر نام رسمی شهر با حفظ شناسهٔ داخلی، استان و کد پستکس.
    /// اگر نام جدید پس از حذف فاصله‌های ابتدا و انتها تغییری نداشته باشد، زمان به‌روزرسانی تغییر نمی‌کند.
    /// </summary>
    public void UpdateName(string name)
    {
        var normalized = NormalizeName(name);
        if (string.Equals(Name, normalized, StringComparison.Ordinal))
        {
            return;
        }

        Name = normalized;
        UpdatedAt = DateTime.UtcNow;
    }

    private static string NormalizeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new DomainException(DomainErrors.City_NameRequired);
        }

        var trimmed = name.Trim();
        if (trimmed.Length > NameMaxLength)
        {
            throw new DomainException(DomainErrors.City_NameTooLong);
        }

        return trimmed;
    }
}
