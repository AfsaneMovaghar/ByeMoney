using System.Text.Json.Serialization;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;

public sealed record CatalogShippingRegionResponse(
    Guid Id,
    string Code,
    string DisplayName);

public sealed record CatalogShippingOriginResponse(
    string OriginId,
    string DisplayName,
    CatalogShippingRegionResponse Region);

public sealed record AdminShippingRegionResponse(
    Guid Id,
    string Code,
    string DisplayName,
    bool IsActive,
    int OriginCount,
    int ActiveOriginCount,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

public sealed record ShippingSenderProfileDto(
    string FirstName,
    string LastName,
    string MobileNo,
    string TelephoneNo,
    string? CompanyName,
    string? NationalCode,
    string Address,
    int CityId,
    string CityName,
    Guid? InternalCityId,
    Guid? ProvinceId,
    string? ProvinceName,
    string CityMatchStatus,
    string? PostCode,
    double? Lat,
    double? Lon);

/// <summary>
/// ورودی نوشتن پروفایل فرستنده: فقط شناسه‌های داخلی استان و شهر پذیرفته می‌شوند.
/// فیلدهای دستی نام/کد شهر با رد اعضای ناشناخته مسدود می‌شوند.
/// </summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpsertShippingSenderProfileDto(
    string FirstName,
    string LastName,
    string MobileNo,
    string TelephoneNo,
    string? CompanyName,
    string? NationalCode,
    string Address,
    Guid ProvinceId,
    Guid InternalCityId,
    string? PostCode,
    double? Lat,
    double? Lon);

public sealed record AdminShippingOriginResponse(
    Guid Id,
    string OriginId,
    string SellerId,
    string DisplayName,
    Guid RegionId,
    string RegionCode,
    string RegionDisplayName,
    bool RegionIsActive,
    bool IsActive,
    bool HasSenderProfile,
    bool IsSampleSenderProfile,
    bool HasPickupCoordinates,
    bool HasSettings,
    bool IsOperational,
    ShippingSenderProfileDto? SenderProfile,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc,
    bool? CatalogSyncSucceeded = null);

public sealed record RegionOriginCounts(
    int TotalCount,
    int ActiveCount);

public sealed record LegacyPostexSenderData(
    string? FirstName,
    string? LastName,
    string? MobileNo,
    string? TelephoneNo,
    string? CompanyName,
    string? NationalCode,
    string? Address,
    int? CityId,
    string? CityName,
    string? PostCode,
    double? Lat,
    double? Lon);

public sealed record ImportShippingOriginSourceItem(
    string? OriginId,
    string? DisplayName,
    int? CityId,
    string? CityName,
    string? RegionCode,
    LegacyPostexSenderData? SenderProfile);

public sealed record ImportOriginRegionMapping(
    string? OriginId,
    string? RegionCode);

public sealed record ImportIssueDto(
    string Code,
    string Severity,
    string Message);

public sealed record ImportShippingOriginItemReport(
    string? OriginId,
    string Action,
    bool IsOperationalCandidate,
    string? ResolvedRegionCode,
    bool HasSenderProfile,
    bool IsActiveResult,
    Guid? OriginEntityId,
    IReadOnlyList<ImportIssueDto> Issues);

public sealed record UnmatchedPostexSenderReport(
    string OriginId,
    int? CityId,
    string? CityName,
    bool IsSampleProfile,
    IReadOnlyList<ImportIssueDto> Issues);

public sealed record ImportShippingOriginsReport(
    bool DryRun,
    int TotalSourceItems,
    int CreatedCompleteCount,
    int CreatedIncompleteCount,
    int SkippedExistingCount,
    int SkippedInvalidCount,
    int UnmatchedPostexSenderCount,
    IReadOnlyList<ImportShippingOriginItemReport> Items,
    IReadOnlyList<UnmatchedPostexSenderReport> UnmatchedPostexSenders);
