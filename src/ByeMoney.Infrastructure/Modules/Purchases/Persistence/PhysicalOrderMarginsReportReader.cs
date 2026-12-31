using ByeMoney.Application.Modules.Purchases.Reports;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Application.Modules.Purchases.Reports.Interfaces;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ByeMoney.Infrastructure.Modules.Purchases.Persistence;

public sealed class PhysicalOrderMarginsReportReader(ApplicationDbContext db) : IPhysicalOrderMarginsReportReader
{
    public async Task<PhysicalOrderMarginsReport> GetAsync(PhysicalOrderMarginsFilter filter, CancellationToken ct)
    {
        var page = Math.Max(1, filter.Page);
        var pageSize = Math.Clamp(filter.PageSize, 1, 100);
        var scopeId = string.IsNullOrWhiteSpace(filter.ScopeId)
            ? FinancialScope.TarheElahi
            : filter.ScopeId.Trim();

        var orders = db.Set<Cart>().AsNoTracking()
            .Where(cart => db.Set<PhysicalProductPurchase>().Any(purchase =>
                purchase.CartId == cart.Id && purchase.ScopeId == scopeId));

        if (filter.FromUtc is DateTime fromUtc)
        {
            orders = orders.Where(cart =>
                db.Set<PhysicalProductPurchase>()
                    .Where(purchase => purchase.CartId == cart.Id && purchase.ScopeId == scopeId)
                    .Min(purchase => purchase.CreatedAtUtc) >= fromUtc);
        }

        if (filter.ToUtc is DateTime toUtc)
        {
            orders = orders.Where(cart =>
                db.Set<PhysicalProductPurchase>()
                    .Where(purchase => purchase.CartId == cart.Id && purchase.ScopeId == scopeId)
                    .Min(purchase => purchase.CreatedAtUtc) < toUtc);
        }

        var projected = orders.Select(cart => new
        {
            CartId = cart.Id,
            cart.ScopeId,
            PurchasedAtUtc = db.Set<PhysicalProductPurchase>()
                .Where(purchase => purchase.CartId == cart.Id && purchase.ScopeId == scopeId)
                .Min(purchase => purchase.CreatedAtUtc),
            cart.ShippingAmountInNoor,
            cart.PackagingAmountInNoor,
            cart.ActualCarrierCostIrr,
            cart.CancelledPostexShipment,
            cart.AdminFreeReason,
            cart.CouponCode
        });

        var totalCount = await projected.CountAsync(ct);
        var zeroShippingCount = await projected.CountAsync(cart => cart.ShippingAmountInNoor == 0m, ct);
        var pageHeaders = await projected
            .OrderByDescending(cart => cart.PurchasedAtUtc)
            .ThenBy(cart => cart.CartId)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);

        if (pageHeaders.Count == 0)
        {
            return new PhysicalOrderMarginsReport(
                [],
                page,
                pageSize,
                totalCount,
                new PhysicalOrderMarginsSummary(zeroShippingCount));
        }

        var cartIds = pageHeaders.Select(cart => cart.CartId).ToArray();
        var lineRows = await db.Set<PhysicalProductPurchase>().AsNoTracking()
            .Where(purchase => cartIds.Contains(purchase.CartId) && purchase.ScopeId == scopeId)
            .Select(purchase => new
            {
                purchase.CartId,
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

        var linesByCart = lineRows.GroupBy(line => line.CartId).ToDictionary(group => group.Key, group => group.ToList());
        var refundByCart = shippingRefunds.ToDictionary(row => row.CartId, row => row.Amount);
        var items = new List<PhysicalOrderMarginReportItem>(pageHeaders.Count);
        foreach (var header in pageHeaders)
        {
            var lines = linesByCart[header.CartId]
                .Select(line => PhysicalProductProfitCalculator.Compute(
                    line.Quantity,
                    line.CancelledQuantity,
                    line.PaidAmountInNoor,
                    line.RefundedRegularInNoor,
                    line.RefundedGiftInNoor,
                    line.UnitSupplyCostAmount,
                    line.ReferenceRialPerNoor,
                    line.GiftAmountInNoor,
                    line.ItemDiscountInNoor,
                    line.CouponDiscountInNoor))
                .ToList();
            var figures = PhysicalOrderMarginCalculator.Aggregate(
                lines,
                new PhysicalOrderLogistics(
                    header.ShippingAmountInNoor,
                    refundByCart.GetValueOrDefault(header.CartId),
                    header.PackagingAmountInNoor,
                    header.ActualCarrierCostIrr,
                    header.AdminFreeReason));
            items.Add(new PhysicalOrderMarginReportItem(
                header.CartId,
                header.ScopeId,
                header.PurchasedAtUtc,
                figures.ItemCount,
                figures.TotalNetQuantity,
                figures.NetItemsSalesInNoor,
                figures.NetItemsSalesInIrr,
                figures.TotalDiscountInNoor,
                figures.NetItemDiscountInNoor,
                figures.NetCouponDiscountInNoor,
                header.CouponCode,
                figures.NetGiftConsumedInNoor,
                figures.NetGiftConsumedInIrr,
                figures.TotalCogsInIrr,
                figures.ItemsProfitBeforeIncentivesInIrr,
                figures.OrderContributionAfterGiftInIrr,
                figures.NetShippingRevenueInNoor,
                figures.PackagingAmountInNoor,
                figures.ActualCarrierCostIrr,
                figures.HasPhysicalShipmentWithZeroShippingRevenue,
                figures.IsAdminFreeOrder,
                figures.ProfitCompletenessStatus,
                figures.MissingComponents,
                figures.ItemsProfitInNoor,
                figures.ReferenceRialPerNoorRates,
                header.CancelledPostexShipment?.CostIrr,
                header.CancelledPostexShipment is null ? null : header.CancelledPostexShipment.RefundConfirmedAtUtc.HasValue));
        }

        return new PhysicalOrderMarginsReport(
            items,
            page,
            pageSize,
            totalCount,
            new PhysicalOrderMarginsSummary(zeroShippingCount));
    }
}
