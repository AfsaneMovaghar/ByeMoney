using ByeMoney.Application.Modules.Purchases.History.DTOs;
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
            query = query.Where(x => x.pp.ExternalProductId == externalProductId);
        }

        var totalCount = await query.CountAsync(ct);

        var items = await query
            .OrderByDescending(x => x.pp.CreatedAtUtc)
            .ThenByDescending(x => x.pp.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new ProductSalesLineReportItem(
                x.pp.Id.Value,
                x.pp.CartId,
                x.pp.ScopeId,
                x.pp.CreatedAtUtc,
                x.pp.ExternalProductId,
                x.pp.ProductTitle,
                x.pp.Quantity,
                x.pp.CancelledQuantity,
                x.pp.UnitPriceInNoor,
                x.pp.UnitPriceInNoor * x.pp.Quantity,
                x.pp.ItemDiscountInNoor,
                x.pp.CouponDiscountInNoor,
                x.pp.PaidAmountInNoor,
                x.pp.RegularAmountInNoor,
                x.pp.GiftAmountInNoor,
                x.pp.RefundedRegularInNoor,
                x.pp.RefundedGiftInNoor,
                x.pp.UnitSupplyCostAmount,
                x.pp.UnitSupplyCostCurrency,
                x.pp.ReferenceRialPerNoorAtPurchaseTime,
                x.c.ShippingAmountInNoor,
                x.c.PackagingAmountInNoor,
                x.c.EstimatedCarrierCostIrr,
                x.c.ActualCarrierCostIrr,
                x.c.ActualCarrierCostCurrency,
                x.pp.LedgerTransactionId.HasValue ? "Paid" : "Pending",
                x.pp.DeliveryStatus.ToString()))
            .ToListAsync(ct);

        return new PurchasePage<ProductSalesLineReportItem>(items, page, pageSize, totalCount);
    }
}
