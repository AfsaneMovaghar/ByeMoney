using System.Text.Json;

namespace ByeMoney.Application.Modules.Geography.DTOs;

public sealed record PostexCityDto(int PostexCode, string Name);

public sealed record PostexProvinceDto(
    int PostexCode,
    string Name,
    IReadOnlyList<PostexCityDto> Cities);

public enum PostexLocalityFetchOutcome
{
    Succeeded,
    NotConfigured,
    Failed,
    Timeout,
    InvalidPayload
}

public sealed record GeographyIssueDto(
    string Code,
    string EntityType,
    int? PostexCode,
    string? Name,
    int? ProvincePostexCode,
    int? ExpectedProvincePostexCode,
    int? RelatedPostexCode,
    string Message);

public sealed record ResolvedDuplicateCityDto(
    int PostexCode,
    int ProvincePostexCode,
    string CanonicalName,
    IReadOnlyList<string> ObservedNames,
    int OccurrenceCount);

public sealed record PostexLocalityFetchResult(
    PostexLocalityFetchOutcome Outcome,
    IReadOnlyList<PostexProvinceDto>? Provinces,
    int? HttpStatusCode,
    IReadOnlyList<GeographyIssueDto> Issues,
    IReadOnlyList<ResolvedDuplicateCityDto>? ResolvedDuplicates = null);

public sealed record GeographyEntitySyncCounts(
    int Inserted,
    int Updated,
    int Unchanged,
    int Discrepancies);

public sealed record StrapiProvinceSnapshotItem(
    long? Id,
    string? DocumentId,
    JsonElement? ExternalId,
    string? Name);

public sealed record StrapiCitySnapshotItem(
    long? Id,
    string? DocumentId,
    JsonElement? ExternalId,
    string? Name,
    JsonElement? ProvinceExternalId,
    JsonElement? ProvinceId);

public sealed record GeographyReferenceCodesDto(
    IReadOnlyList<int>? ProvinceCodes = null,
    IReadOnlyList<int>? CityCodes = null);

public sealed record StrapiLocalitySnapshotDto(
    IReadOnlyList<StrapiProvinceSnapshotItem>? Provinces,
    IReadOnlyList<StrapiCitySnapshotItem>? Cities);

public sealed record StrapiReconciliationItemDto(
    string EntityType,
    string Category,
    int? PostexCode,
    int? StrapiProvinceCode,
    int? TargetProvinceCode,
    string? StrapiName,
    string? TargetName,
    long? StrapiId,
    string? StrapiDocumentId,
    string Message);

public sealed record StrapiReconciliationSummaryDto(
    int MatchedProvinces,
    int MatchedCities,
    int ProvinceNameDifferences,
    int CityNameDifferences,
    int CityProvinceMismatches,
    int InvalidOrDuplicateCodes,
    int ProvincesOnlyInByeMoney,
    int ProvincesOnlyInStrapi,
    int CitiesOnlyInByeMoney,
    int CitiesOnlyInStrapi,
    int PossibleStaticBootstrapCities);

public sealed record StrapiReconciliationReportDto(
    StrapiReconciliationSummaryDto Summary,
    IReadOnlyList<StrapiReconciliationItemDto> Items);

public sealed record SyncGeographyReportDto(
    bool DryRun,
    bool Applied,
    string DatasetFingerprint,
    GeographyEntitySyncCounts Provinces,
    GeographyEntitySyncCounts Cities,
    IReadOnlyList<GeographyIssueDto> Issues,
    StrapiReconciliationReportDto? StrapiReconciliation,
    IReadOnlyList<ResolvedDuplicateCityDto>? ResolvedDuplicates = null);

public sealed record SyncGeographyOutcomeDto(
    bool IsBlocked,
    SyncGeographyReportDto Report,
    string? FailureErrorCode = null,
    string? FailureMessage = null);
