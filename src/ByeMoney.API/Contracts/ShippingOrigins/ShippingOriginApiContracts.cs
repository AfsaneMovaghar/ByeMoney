using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;

namespace ByeMoney.API.Contracts.ShippingOrigins;

public sealed record ShippingOriginErrorResponse(
    string ErrorCode,
    string Message);

public sealed record UpdateShippingRegionApiRequest(
    string? DisplayName,
    bool? IsActive);

public sealed record CreateShippingOriginApiRequest(
    string OriginId,
    string DisplayName,
    Guid RegionId,
    ShippingSenderProfileDto? SenderProfile = null,
    bool IsActive = false);

public sealed record UpdateShippingOriginApiRequest(
    string? DisplayName,
    Guid? RegionId);

public sealed record UpdateShippingOriginSenderProfileApiRequest(
    ShippingSenderProfileDto? SenderProfile);

public sealed record SetShippingOriginStatusApiRequest(
    bool IsActive);

public sealed record ImportShippingOriginsApiRequest(
    IReadOnlyList<ImportShippingOriginSourceItem> Origins,
    IReadOnlyList<ImportOriginRegionMapping>? RegionMappings = null,
    bool DryRun = true,
    bool UseConfiguredPostexSenders = true);
