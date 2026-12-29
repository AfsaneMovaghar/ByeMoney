using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;

namespace ByeMoney.API.Contracts.ShippingOrigins;

public sealed record ShippingOriginErrorResponse(
    string ErrorCode,
    string Message);

public sealed record CreateShippingRegionApiRequest(
    string Code,
    string DisplayName,
    bool IsActive = false);

public sealed record UpdateShippingRegionApiRequest(
    string? DisplayName,
    bool? IsActive);

public sealed record AssignShippingRegionOperatorApiRequest(
    Guid UserId);

public sealed record CreateShippingOriginApiRequest(
    string OriginId,
    string DisplayName,
    Guid RegionId,
    UpsertShippingSenderProfileDto? SenderProfile = null,
    bool IsActive = false);

public sealed record UpdateShippingOriginApiRequest(
    string? DisplayName,
    Guid? RegionId);

public sealed record UpdateShippingOriginSenderProfileApiRequest(
    UpsertShippingSenderProfileDto? SenderProfile);

public sealed record SetShippingOriginStatusApiRequest(
    bool IsActive);

public sealed record ImportShippingOriginsApiRequest(
    IReadOnlyList<ImportShippingOriginSourceItem> Origins,
    IReadOnlyList<ImportOriginRegionMapping>? RegionMappings = null,
    bool DryRun = true,
    bool UseConfiguredPostexSenders = true);

public sealed record UpsertShippingOriginSettingApiRequest(
    string? CostMode,
    decimal? FixedAmountInNoor,
    decimal? FreeShippingThresholdInNoor,
    string? PackagingMode,
    decimal? PackagingAmountInNoor,
    string? CollectionType,
    string? CourierCode,
    string? ServiceType);

public sealed record ImportShippingOriginSettingsApiRequest(
    LegacyStrapiShippingSettingSource Source,
    IReadOnlyList<string>? OriginIds = null,
    bool DryRun = true);
