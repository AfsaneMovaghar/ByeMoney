namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;

public sealed record ShippingRegionOperatorResponse(
    Guid RegionId,
    Guid UserId,
    string ExternalUserId,
    string? DisplayName,
    string? Phone,
    bool IsActive,
    DateTime AssignedAtUtc);

public sealed record ShippingRegionOperatorCandidateResponse(
    Guid UserId,
    string ExternalUserId,
    string? DisplayName,
    string? Phone,
    IReadOnlyList<string> Roles);
