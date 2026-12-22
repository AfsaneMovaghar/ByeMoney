using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Geography;

/// <summary>
/// استان به‌عنوان مرجع جغرافیایی عمومی و مستقل از مبدأ/منطقه ارسال.
/// شناسهٔ داخلی مستقل از <see cref="PostexCode"/> است و تغییر نام تأثیری روی آن‌ها ندارد.
/// </summary>
public sealed class Province : BaseEntity<ProvinceId>
{
    public const int NameMaxLength = 100;

    public string Name { get; private set; } = null!;
    public int PostexCode { get; private set; }

    private Province() { }

    public static Province Create(ProvinceId id, string name, int postexCode)
    {
        if (id.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.Province_InvalidId);
        }

        if (postexCode < 1)
        {
            throw new DomainException(DomainErrors.Province_InvalidPostexCode);
        }

        var normalizedName = NormalizeName(name);

        return new Province
        {
            Id = id,
            Name = normalizedName,
            PostexCode = postexCode
        };
    }

    /// <summary>
    /// تغییر نام رسمی استان با حفظ شناسهٔ داخلی و کد پستکس.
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
            throw new DomainException(DomainErrors.Province_NameRequired);
        }

        var trimmed = name.Trim();
        if (trimmed.Length > NameMaxLength)
        {
            throw new DomainException(DomainErrors.Province_NameTooLong);
        }

        return trimmed;
    }
}
