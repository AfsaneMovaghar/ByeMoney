using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Services;

public static class ShippingOriginMapper
{
    public static AdminShippingRegionResponse ToAdminRegionResponse(
        ShippingRegion region,
        RegionOriginCounts counts) =>
        new(
            Id: region.Id.Value,
            Code: region.Code,
            DisplayName: region.DisplayName,
            IsActive: region.IsActive,
            OriginCount: counts.TotalCount,
            ActiveOriginCount: counts.ActiveCount,
            CreatedAtUtc: region.CreatedAtUtc,
            UpdatedAtUtc: region.UpdatedAt);

    public static AdminShippingOriginResponse ToAdminOriginResponse(
        ShippingOrigin origin,
        ShippingRegion region)
    {
        var isSample = ShippingSenderProfileInspector.IsSampleProfile(origin.SenderProfile);
        var hasCoordinates = origin.SenderProfile?.HasPickupCoordinates ?? false;
        var isOperational = origin.IsActive &&
            region.IsActive &&
            origin.HasSenderProfile &&
            !isSample;

        return new AdminShippingOriginResponse(
            Id: origin.Id.Value,
            OriginId: origin.OriginId,
            SellerId: origin.SellerId,
            DisplayName: origin.DisplayName,
            RegionId: region.Id.Value,
            RegionCode: region.Code,
            RegionDisplayName: region.DisplayName,
            RegionIsActive: region.IsActive,
            IsActive: origin.IsActive,
            HasSenderProfile: origin.HasSenderProfile,
            IsSampleSenderProfile: isSample,
            HasPickupCoordinates: hasCoordinates,
            IsOperational: isOperational,
            SenderProfile: ShippingSenderProfileInspector.ToDto(origin.SenderProfile),
            CreatedAtUtc: origin.CreatedAtUtc,
            UpdatedAtUtc: origin.UpdatedAt);
    }
}
