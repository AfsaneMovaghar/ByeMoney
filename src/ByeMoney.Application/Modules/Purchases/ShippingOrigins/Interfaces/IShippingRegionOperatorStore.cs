using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;

public enum ShippingRegionOperatorSaveResult
{
    Saved,
    DuplicateAssignment
}

public interface IShippingRegionOperatorStore
{
    Task<bool> RegionExistsAsync(ShippingRegionId regionId, string sellerId, CancellationToken ct);

    Task<User?> GetUserAsync(UserId userId, CancellationToken ct);

    Task<bool> AssignmentExistsAsync(ShippingRegionId regionId, UserId userId, CancellationToken ct);

    Task<ShippingRegionOperator?> GetAssignmentAsync(ShippingRegionId regionId, UserId userId, CancellationToken ct);

    Task<IReadOnlyList<ShippingRegionOperatorResponse>> ListOperatorsAsync(
        ShippingRegionId regionId,
        string sellerId,
        CancellationToken ct);

    Task<IReadOnlyList<ShippingRegionOperatorCandidateResponse>> ListCandidatesAsync(
        string? search,
        CancellationToken ct);

    void Add(ShippingRegionOperator assignment);

    void Remove(ShippingRegionOperator assignment);

    Task<ShippingRegionOperatorSaveResult> SaveChangesAsync(CancellationToken ct);
}
