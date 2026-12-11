namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

public sealed record PhysicalOrderMarginsFilter(
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    string? ScopeId = null,
    int Page = 1,
    int PageSize = 20);
