using ByeMoney.Application.Modules.Purchases.Reports;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class SalesProfitSummaryReader(ApplicationDbContext db) : ISalesProfitSummaryReader
{
    public async Task<SalesProfitSummaryReport> GetAsync(SalesProfitSummaryFilter filter, CancellationToken ct)
    {
        var scopeId = string.IsNullOrWhiteSpace(filter.ScopeId)
            ? FinancialScope.TarheElahi
            : filter.ScopeId.Trim();
        var fromUtc = filter.FromUtc;
        var toUtc = filter.ToUtc;

        var headers = await db.Set<Cart>().AsNoTracking()
            .Where(cart => db.Set<PhysicalProductPurchase>().Any(purchase =>
                purchase.CartId == cart.Id && purchase.ScopeId == scopeId))
            .Where(cart =>
                db.Set<PhysicalProductPurchase>()
                    .Where(purchase => purchase.CartId == cart.Id && purchase.ScopeId == scopeId)
                    .Min(purchase => purchase.CreatedAtUtc) >= fromUtc)
            .Where(cart =>
                db.Set<PhysicalProductPurchase>()
                    .Where(purchase => purchase.CartId == cart.Id && purchase.ScopeId == scopeId)
                    .Min(purchase => purchase.CreatedAtUtc) < toUtc)
            .Select(cart => new
            {
                CartId = cart.Id,
                cart.ShippingAmountInNoor,
                cart.PackagingAmountInNoor
            })
            .ToListAsync(ct);

        if (headers.Count == 0)
        {
            return SalesProfitSummaryAggregator.Aggregate(fromUtc, toUtc, scopeId, [], []);
        }

        var cartIds = headers.Select(cart => cart.CartId).ToArray();
        var lineRows = await db.Set<PhysicalProductPurchase>().AsNoTracking()
            .Where(purchase => cartIds.Contains(purchase.CartId) && purchase.ScopeId == scopeId)
            .Select(purchase => new
            {
                purchase.CartId,
                purchase.ExternalProductId,
                purchase.ExternalParentId,
                purchase.ProductTitle,
                purchase.CreatedAtUtc,
                purchase.Quantity,
                purchase.CancelledQuantity,
                purchase.PaidAmountInNoor,
                purchase.RefundedRegularInNoor,
                purchase.RefundedGiftInNoor,
                purchase.UnitSupplyCostAmount,
                ReferenceRialPerNoor = purchase.ReferenceRialPerNoorAtPurchaseTime,
                purchase.GiftAmountInNoor,
                purchase.ItemDiscountInNoor,
                purchase.CouponDiscountInNoor
            })
            .ToListAsync(ct);

        var shippingRefunds = await db.Set<PhysicalProductCancellation>().AsNoTracking()
            .Where(cancellation => cartIds.Contains(cancellation.CartId))
            .GroupBy(cancellation => cancellation.CartId)
            .Select(group => new
            {
                CartId = group.Key,
                Amount = group.Sum(cancellation =>
                    cancellation.ShippingRegularRefundInNoor + cancellation.ShippingGiftRefundInNoor)
            })
            .ToListAsync(ct);

        var productLines = new List<SalesProfitProductLine>(lineRows.Count);
        var linesByCart = new Dictionary<Guid, List<PhysicalProductProfit>>();
        foreach (var line in lineRows)
        {
            var profit = PhysicalProductProfitCalculator.Compute(
                line.Quantity,
                line.CancelledQuantity,
                line.PaidAmountInNoor,
                line.RefundedRegularInNoor,
                line.RefundedGiftInNoor,
                line.UnitSupplyCostAmount,
                line.ReferenceRialPerNoor,
                line.GiftAmountInNoor,
                line.ItemDiscountInNoor,
                line.CouponDiscountInNoor);
            productLines.Add(new SalesProfitProductLine(
                line.ExternalProductId,
                line.ProductTitle,
                line.CreatedAtUtc,
                profit,
                line.ExternalParentId));

            if (!linesByCart.TryGetValue(line.CartId, out var cartLines))
            {
                cartLines = [];
                linesByCart.Add(line.CartId, cartLines);
            }

            cartLines.Add(profit);
        }

        var refundByCart = shippingRefunds.ToDictionary(row => row.CartId, row => row.Amount);
        var orders = new List<PhysicalOrderMarginFigures>(headers.Count);
        foreach (var header in headers)
        {
            var figures = PhysicalOrderMarginCalculator.Aggregate(
                linesByCart[header.CartId],
                new PhysicalOrderLogistics(
                    header.ShippingAmountInNoor,
                    refundByCart.GetValueOrDefault(header.CartId),
                    header.PackagingAmountInNoor,
                    null,
                    null));
            orders.Add(figures);
        }

        return SalesProfitSummaryAggregator.Aggregate(fromUtc, toUtc, scopeId, orders, productLines);
    }
}
