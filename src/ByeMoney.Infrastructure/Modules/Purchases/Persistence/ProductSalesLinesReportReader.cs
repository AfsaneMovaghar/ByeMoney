using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Purchases.Reports;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class ProductSalesLinesReportReader(ApplicationDbContext db) : IProductSalesLinesReportReader
{
    public async Task<PurchasePage<ProductSalesLineReportItem>> GetProductSalesLinesAsync(
        ProductSalesLinesFilter filter, CancellationToken ct)
    {
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);
        var scopeId = string.IsNullOrWhiteSpace(filter.ScopeId) ? null : filter.ScopeId.Trim();
        var externalProductId = string.IsNullOrWhiteSpace(filter.ExternalProductId)
            ? null
            : filter.ExternalProductId.Trim();
        var normalizedSearch = OrderSearchNormalization.NormalizePersianText(filter.Search);

        var query =
            from pp in db.Set<PhysicalProductPurchase>().AsNoTracking()
            join c in db.Set<Cart>().AsNoTracking() on pp.CartId equals c.Id
            select new { pp, c };

        if (filter.FromUtc.HasValue)
        {
            query = query.Where(x => x.pp.CreatedAtUtc >= filter.FromUtc.Value);
        }

        if (filter.ToUtc.HasValue)
        {
            query = query.Where(x => x.pp.CreatedAtUtc < filter.ToUtc.Value);
        }

        if (scopeId is not null)
        {
            query = query.Where(x => x.pp.ScopeId == scopeId);
        }

        if (externalProductId is not null)
        {
            query = query.Where(x =>
                x.pp.ExternalProductId == externalProductId ||
                x.pp.ExternalParentId == externalProductId);
        }

        if (!string.IsNullOrEmpty(normalizedSearch))
        {
            var lowerTerm = normalizedSearch.ToLowerInvariant();
            query = query.Where(x =>
                x.pp.ExternalProductId.ToLower().Contains(lowerTerm) ||
                (x.pp.ExternalParentId != null && x.pp.ExternalParentId.ToLower().Contains(lowerTerm)) ||
                (x.pp.ProductTitle ?? "")
                    .Replace("ي", "ی")
                    .Replace("ك", "ک")
                    .ToLower()
                    .Contains(lowerTerm));
        }

        var totalCount = await query.CountAsync(ct);

        var rows = await query
            .OrderByDescending(x => x.pp.CreatedAtUtc)
            .ThenByDescending(x => x.pp.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                PurchaseId = x.pp.Id.Value,
                x.pp.CartId,
                x.pp.ScopeId,
                PurchasedAtUtc = x.pp.CreatedAtUtc,
                x.pp.ExternalProductId,
                x.pp.ExternalParentId,
                x.pp.ProductTitle,
                x.pp.Quantity,
                x.pp.CancelledQuantity,
                x.pp.UnitPriceInNoor,
                GrossTotalInNoor = x.pp.UnitPriceInNoor * x.pp.Quantity,
                x.pp.ItemDiscountInNoor,
                x.pp.CouponDiscountInNoor,
                x.pp.PaidAmountInNoor,
                x.pp.RegularAmountInNoor,
                x.pp.GiftAmountInNoor,
                x.pp.RefundedRegularInNoor,
                x.pp.RefundedGiftInNoor,
                x.pp.UnitSupplyCostAmount,
                x.pp.UnitSupplyCostCurrency,
                ReferenceRialPerNoor = x.pp.ReferenceRialPerNoorAtPurchaseTime,
                CartShippingChargedInNoor = x.c.ShippingAmountInNoor,
                x.c.PackagingAmountInNoor,
                x.c.EstimatedCarrierCostIrr,
                x.c.ActualCarrierCostIrr,
                x.c.CancelledPostexShipment,
                x.c.ActualCarrierCostCurrency,
                FinancialStatus = x.pp.LedgerTransactionId.HasValue ? "Paid" : "Pending",
                DeliveryStatus = x.pp.DeliveryStatus.ToString(),
                CartRefundedShippingAmountInNoor = db.Set<PhysicalProductCancellation>()
                    .Where(c => c.CartId == x.c.Id)
                    .Sum(c => (decimal?)(c.ShippingRegularRefundInNoor + c.ShippingGiftRefundInNoor)) ?? 0m
            })
            .ToListAsync(ct);

        var items = rows.Select(x =>
        {
            var profit = PhysicalProductProfitCalculator.Compute(
                x.Quantity,
                x.CancelledQuantity,
                x.PaidAmountInNoor,
                x.RefundedRegularInNoor,
                x.RefundedGiftInNoor,
                x.UnitSupplyCostAmount,
                x.ReferenceRialPerNoor,
                x.GiftAmountInNoor,
                x.ItemDiscountInNoor,
                x.CouponDiscountInNoor);
            return new ProductSalesLineReportItem(
                x.PurchaseId,
                x.CartId,
                x.ScopeId,
                x.PurchasedAtUtc,
                x.ExternalProductId,
                x.ProductTitle,
                x.Quantity,
                x.CancelledQuantity,
                x.UnitPriceInNoor,
                x.GrossTotalInNoor,
                x.ItemDiscountInNoor,
                x.CouponDiscountInNoor,
                x.PaidAmountInNoor,
                x.RegularAmountInNoor,
                x.GiftAmountInNoor,
                x.RefundedRegularInNoor,
                x.RefundedGiftInNoor,
                x.UnitSupplyCostAmount,
                x.UnitSupplyCostCurrency,
                x.ReferenceRialPerNoor,
                x.CartShippingChargedInNoor,
                x.PackagingAmountInNoor,
                x.EstimatedCarrierCostIrr,
                x.ActualCarrierCostIrr,
                x.ActualCarrierCostCurrency,
                x.FinancialStatus,
                x.DeliveryStatus,
                profit.NetQuantity,
                profit.NetSalesInNoor,
                profit.CogsInIrr,
                profit.NetSalesInIrr,
                profit.ProductProfitInIrr,
                profit.Status,
                x.CartRefundedShippingAmountInNoor,
                x.CartShippingChargedInNoor - x.CartRefundedShippingAmountInNoor,
                profit.TotalDiscountInNoor,
                profit.NetGiftConsumedInNoor,
                profit.NetGiftConsumedInIrr,
                profit.ItemContributionAfterGiftInIrr,
                profit.ProfitCompletenessStatus,
                profit.MissingComponents,
                profit.NetItemDiscountInNoor,
                profit.ProductProfitInNoor,
                x.ExternalParentId,
                x.CancelledPostexShipment?.CostIrr,
                x.CancelledPostexShipment is null ? null : x.CancelledPostexShipment.RefundConfirmedAtUtc.HasValue);
        }).ToList();

        return new PurchasePage<ProductSalesLineReportItem>(items, page, pageSize, totalCount);
    }
}
