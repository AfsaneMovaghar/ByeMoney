using ByeMoney.Application.Modules.Geography.DTOs;

namespace ByeMoney.API.Contracts.Geography;

public sealed record SyncGeographyApiRequest(
    bool DryRun = true,
    string? ExpectedFingerprint = null,
    StrapiLocalitySnapshotDto? StrapiSnapshot = null,
    GeographyReferenceCodesDto? ReferenceCodes = null);

public sealed record GeographyErrorResponse(
    string ErrorCode,
    string Message,
    SyncGeographyReportDto? Report = null,
    IReadOnlyList<GeographyIssueDto>? Issues = null);
