using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Resources;

namespace ByeMoney.Domain.Modules.Purchases;

/// <summary>
/// انتساب مسئول ارسال به یک منطقهٔ ارسال (<see cref="RegionId"/>) در محدودهٔ فروشنده (<see cref="SellerId"/>).
/// مسئول منطقه صرفاً اجازهٔ مشاهده و عملیات ارسال سفارش‌های مناطق منتسب‌شده را دارد.
/// </summary>
public sealed class ShippingRegionOperator
{
    public ShippingRegionId RegionId { get; private set; }
    public UserId UserId { get; private set; }
    public string SellerId { get; private set; } = null!;
    public DateTime AssignedAtUtc { get; private set; }
    public bool IsActive { get; private set; } = true;

    private ShippingRegionOperator() { }

    public static ShippingRegionOperator Create(
        ShippingRegionId regionId,
        UserId userId,
        string sellerId,
        DateTime assignedAtUtc)
    {
        if (regionId.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.ShippingRegion_InvalidId);
        }

        if (userId.Value == Guid.Empty)
        {
            throw new DomainException(DomainErrors.ShippingRegion_InvalidId);
        }

        var validatedSellerId = FinancialScope.Require(sellerId);

        return new ShippingRegionOperator
        {
            RegionId = regionId,
            UserId = userId,
            SellerId = validatedSellerId,
            AssignedAtUtc = assignedAtUtc.Kind == DateTimeKind.Utc
                ? assignedAtUtc
                : assignedAtUtc.ToUniversalTime()
        };
    }

    public void Revoke() => IsActive = false;

    public void Reactivate(DateTime assignedAtUtc)
    {
        IsActive = true;
        AssignedAtUtc = assignedAtUtc.Kind == DateTimeKind.Utc
            ? assignedAtUtc
            : assignedAtUtc.ToUniversalTime();
    }
}
