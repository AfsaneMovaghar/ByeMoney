namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

public sealed record ProductSalesLinesFilter(
    DateTime? FromUtc = null,
    DateTime? ToUtc = null,
    string? ScopeId = null,
    string? ExternalProductId = null,
    int Page = 1,
    int PageSize = 20,
    string? Search = null);
