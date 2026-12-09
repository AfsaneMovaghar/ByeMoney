namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

/// <summary>
/// بازه نیمه‌باز <c>[FromUtc, ToUtc)</c> الزامی است. تبدیل تقویم شمسی در کلاینت انجام می‌شود.
/// </summary>
public sealed record SalesProfitSummaryFilter(
    DateTime FromUtc,
    DateTime ToUtc,
    string? ScopeId = null);
