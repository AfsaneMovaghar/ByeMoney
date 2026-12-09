namespace ByeMoney.Application.Modules.Purchases.Reports.DTOs;

/// <summary>
/// جمع بازه. مبلغ کارت‌ها فقط سفارش‌های کامل است و اگر هیچ سفارش کاملی نباشد <c>null</c> می‌ماند، نه صفر.
/// ارسال و بسته‌بندی خارج از سودند و یک‌بار به‌ازای سبد جمع می‌شوند.
/// </summary>
public sealed record SalesProfitSummaryReport(
    DateTime FromUtc,
    DateTime ToUtc,
    string ScopeId,
    int OrderCount,
    int CompleteOrderCount,
    int IncompleteOrderCount,
    decimal? NetItemsSalesInNoor,
    decimal? NetItemsSalesInIrr,
    decimal? TotalCogsInIrr,
    decimal? ItemsProfitBeforeGiftInIrr,
    decimal? ContributionAfterGiftInIrr,
    decimal NetShippingRevenueInNoor,
    decimal? PackagingReceivedInNoor,
    IReadOnlyList<SalesProfitProductSummaryItem> Products);

/// <summary>
/// جمع یک کالا. <see cref="ProfitBeforeGiftInIrr"/> سود کالا پیش از کسر هدیه است، نه سهم پس از هدیه.
/// فقط ردیف‌هایی که سود کالایشان مقدار دارد در فروش ریالی، بهای خرید و سود می‌آیند.
/// تعداد و فروش نوری همهٔ ردیف‌ها را شامل می‌شود.
/// </summary>
public sealed record SalesProfitProductSummaryItem(
    string ExternalProductId,
    string ProductTitle,
    int NetQuantity,
    int LineCount,
    int CompleteLineCount,
    int IncompleteLineCount,
    decimal NetSalesInNoor,
    decimal? NetSalesInIrr,
    decimal? CogsInIrr,
    decimal? ProfitBeforeGiftInIrr);
