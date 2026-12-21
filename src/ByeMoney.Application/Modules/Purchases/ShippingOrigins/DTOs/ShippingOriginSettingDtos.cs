using System.Text.Json;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;

public sealed record AdminShippingOriginSettingResponse(
    Guid OriginEntityId,
    string OriginId,
    string CostMode,
    decimal? FixedAmountInNoor,
    decimal? FreeShippingThresholdInNoor,
    string PackagingMode,
    decimal PackagingAmountInNoor,
    string CollectionType,
    string CourierCode,
    string ServiceType,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc);

/// <summary>
/// دادهٔ خام تنظیمات فعلی ارسال در Strapi برای انتقال یک‌باره به هر مبدأ.
/// نرخ تبدیل ریال به نور و کلید پستکس سراسری می‌مانند و اینجا نگهداری نمی‌شوند.
/// </summary>
public sealed record LegacyStrapiShippingSettingSource(
    string? CostMode,
    JsonElement? FixedAmountInNoor,
    JsonElement? FreeShippingThresholdInNoor,
    string? PackagingMode,
    JsonElement? PackagingAmountInNoor,
    string? CollectionType,
    string? CourierCode,
    string? ServiceType);

public sealed record ParsedShippingOriginSettingPreview(
    string CostMode,
    decimal? FixedAmountInNoor,
    decimal? FreeShippingThresholdInNoor,
    string PackagingMode,
    decimal PackagingAmountInNoor,
    string CollectionType,
    string CourierCode,
    string ServiceType);

public sealed record ImportShippingOriginSettingItemReport(
    string? OriginId,
    Guid? OriginEntityId,
    string? RegionCode,
    bool? IsOriginActive,
    string Action,
    IReadOnlyList<ImportIssueDto> Issues);

public sealed record ImportShippingOriginSettingsReport(
    bool DryRun,
    bool SourceIsValid,
    ParsedShippingOriginSettingPreview? ResolvedSource,
    IReadOnlyList<ImportIssueDto> SourceIssues,
    int TotalTargetOrigins,
    int CreatedCount,
    int SkippedExistingCount,
    int SkippedInvalidCount,
    IReadOnlyList<ImportShippingOriginSettingItemReport> Items);
