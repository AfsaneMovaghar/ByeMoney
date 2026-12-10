using System.Reflection;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Queries.GetPhysicalOrderMarginsReport;
using ByeMoney.Application.Modules.Purchases.Queries.GetProductSalesLinesReport;
using ByeMoney.Application.Modules.Purchases.Reports;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Domain.Modules.Identity.Constants;
using ByeMoney.Domain.Modules.Identity.Permissions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Infrastructure.Modules.Identity.Persistence.Permission;
using ByeMoney.Infrastructure.Modules.Identity.Persistence.Role;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;

namespace ByeMoney.UnitTests;

public class SalesProfitSnapshotTests
{
    private static ShippingAddress SampleAddress() =>
        new("v1", "تهران", "تهران", "1234567890", "خیابان ولیعصر پلاک ۱۰", "علی", "09120000000", "city-1");

    [Fact]
    public void CartSetQuote_And_CartPaymentApply_PreserveDiscounts_UnitSupplyCost_And_NullVsZero_WithoutTouchingCoursePurchase()
    {
        var buyerId = Guid.NewGuid();
        var cartId = Guid.NewGuid();
        var itemsInput = new[]
        {
            new CartItemInput("prod-cost", ProductItemType.Product, 2),
            new CartItemInput("prod-zero", ProductItemType.Product, 1),
            new CartItemInput("prod-null", ProductItemType.Product, 1),
            new CartItemInput("course-1", ProductItemType.Course, 1),
        };

        var cart = Cart.Create(cartId, buyerId, "ext-buyer-1", itemsInput, "COUPON10", FinancialScope.TarheElahi);

        var quoteItems = new List<CartQuoteItem>
        {
            new("course-1", "دوره اول", 100m, 10m, 5m, 85m, ProductItemType.Course, null, 1, null, null, null),
            new("prod-cost", "کتاب با هزینه", 50m, 5m, 10m, 85m, ProductItemType.Product, null, 2, null, 450000m, "IRR"),
            new("prod-null", "کتاب بدون هزینه", 40m, 0m, 0m, 40m, ProductItemType.Product, null, 1, null, null, null),
            new("prod-zero", "کتاب هزینه صفر", 30m, 0m, 0m, 30m, ProductItemType.Product, null, 1, null, 0m, "IRR"),
        };

        cart.SetQuote(
            quoteItems,
            shippingAmountInNoor: 25m,
            shippingRuleLabel: "برآورد پستکس",
            shippingAddress: SampleAddress(),
            shippingOriginId: "ramsar",
            shippingOriginLabel: "رامسر",
            shippingOriginCityId: 573,
            packagingAmountInNoor: 5m,
            estimatedCarrierCostIrr: 200000m);

        cart.PackagingAmountInNoor.Should().Be(5m);
        cart.EstimatedCarrierCostIrr.Should().Be(200000m);
        cart.ItemDiscountInNoor.Should().Be(15m);
        cart.CouponDiscountInNoor.Should().Be(15m);

        var cartProdCost = cart.Items.Single(x => x.ExternalItemId == "prod-cost");
        cartProdCost.ItemDiscountInNoor.Should().Be(5m);
        cartProdCost.CouponDiscountInNoor.Should().Be(10m);
        cartProdCost.UnitSupplyCostAmount.Should().Be(450000m);
        cartProdCost.UnitSupplyCostCurrency.Should().Be("IRR");

        var cartProdZero = cart.Items.Single(x => x.ExternalItemId == "prod-zero");
        cartProdZero.UnitSupplyCostAmount.Should().Be(0m);
        cartProdZero.UnitSupplyCostCurrency.Should().Be("IRR");

        var cartProdNull = cart.Items.Single(x => x.ExternalItemId == "prod-null");
        cartProdNull.UnitSupplyCostAmount.Should().BeNull();
        cartProdNull.UnitSupplyCostCurrency.Should().BeNull();

        var userId = new UserId(buyerId);
        var account = Account.CreateUserAccount(userId, FinancialScope.TarheElahi);
        var wallet = Domain.Modules.Wallet.Wallets.Wallet.Create(account.Id, userId, FinancialScope.TarheElahi);
        wallet.Credit(500m, LedgerBalanceType.Regular);
        wallet.Credit(50m, LedgerBalanceType.Gift);
        var system = Account.CreateSystemAccount(FinancialScope.TarheElahi);

        var records = CartPayment.Apply(cart, new ProvisionedUserWallet(account, wallet), system, referenceRate: 10000m);

        var pCost = records.PhysicalPurchases.Single(x => x.ExternalProductId == "prod-cost");
        pCost.Quantity.Should().Be(2);
        pCost.UnitPriceInNoor.Should().Be(50m);
        pCost.ItemDiscountInNoor.Should().Be(5m);
        pCost.CouponDiscountInNoor.Should().Be(10m);
        pCost.PaidAmountInNoor.Should().Be(85m);
        pCost.UnitSupplyCostAmount.Should().Be(450000m); // unit cost, not 2 * 450000
        pCost.UnitSupplyCostCurrency.Should().Be("IRR");
        pCost.ReferenceRialPerNoorAtPurchaseTime.Should().Be(10000m);
        (pCost.RegularAmountInNoor + pCost.GiftAmountInNoor).Should().Be(85m);

        var pZero = records.PhysicalPurchases.Single(x => x.ExternalProductId == "prod-zero");
        pZero.UnitSupplyCostAmount.Should().Be(0m);
        pZero.UnitSupplyCostCurrency.Should().Be("IRR");

        var pNull = records.PhysicalPurchases.Single(x => x.ExternalProductId == "prod-null");
        pNull.UnitSupplyCostAmount.Should().BeNull();
        pNull.UnitSupplyCostCurrency.Should().BeNull();

        records.Purchases.Should().ContainSingle();
        records.Purchases[0].Snapshot.PriceInNoorAtPurchaseTime.Should().Be(85m);
    }

    [Fact]
    public void Cart_AdminFreeOrder_PreservesUnitSupplyCost_WhenPaidAmountIsZero()
    {
        var buyerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var cart = Cart.CreateAdminOrder(
            Guid.NewGuid(),
            buyerId,
            "ext-buyer-1",
            [new CartItemInput("prod-free", ProductItemType.Product, 2)],
            adminId,
            "هدیه ویژه مدیریت",
            FinancialScope.TarheElahi);

        cart.SetQuote(
            [new CartQuoteItem("prod-free", "کتاب رایگان", 60m, 0m, 0m, 120m, ProductItemType.Product, null, 2, null, 350000m, "IRR")],
            shippingAmountInNoor: 20m,
            shippingRuleLabel: "ارسال ثابت",
            shippingAddress: SampleAddress(),
            shippingOriginId: "ramsar",
            shippingOriginLabel: "رامسر",
            shippingOriginCityId: 573,
            packagingAmountInNoor: 5m,
            estimatedCarrierCostIrr: null);

        var userId = new UserId(buyerId);
        var account = Account.CreateUserAccount(userId, FinancialScope.TarheElahi);
        var wallet = Domain.Modules.Wallet.Wallets.Wallet.Create(account.Id, userId, FinancialScope.TarheElahi);
        var system = Account.CreateSystemAccount(FinancialScope.TarheElahi);

        var records = CartPayment.Apply(cart, new ProvisionedUserWallet(account, wallet), system, referenceRate: 10000m);
        var purchase = records.PhysicalPurchases.Single();

        purchase.PaidAmountInNoor.Should().Be(0m);
        purchase.RegularAmountInNoor.Should().Be(0m);
        purchase.GiftAmountInNoor.Should().Be(0m);
        purchase.UnitSupplyCostAmount.Should().Be(350000m);
        purchase.UnitSupplyCostCurrency.Should().Be("IRR");
    }

    [Fact]
    public void PhysicalPurchase_PartialAndFullCancellation_KeepUnitSupplyCostImmutable()
    {
        var purchase = PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(),
            Guid.NewGuid(),
            new UserId(Guid.NewGuid()),
            "prod-1",
            "کتاب سه‌عددی",
            quantity: 3,
            unitPriceInNoor: 100m,
            paidAmountInNoor: 300m,
            FinancialScope.TarheElahi,
            parcel: null,
            referenceRialPerNoorAtPurchaseTime: 10000m,
            itemDiscountInNoor: 0m,
            couponDiscountInNoor: 0m,
            unitSupplyCostAmount: 250000m,
            unitSupplyCostCurrency: "IRR");
        purchase.MarkDebited(Guid.NewGuid());
        purchase.RecordPaymentShares(new PaymentShares(200m, 100m));

        // لغو جزئی ۱ از ۳
        purchase.RecordCancellation(1, new PaymentShares(66m, 34m));
        purchase.CancelledQuantity.Should().Be(1);
        purchase.RemainingQuantity.Should().Be(2);
        purchase.UnitSupplyCostAmount.Should().Be(250000m);
        (purchase.RemainingQuantity * purchase.UnitSupplyCostAmount!.Value).Should().Be(500000m);

        // لغو ۲ عدد باقی‌مانده (لغو کامل)
        purchase.RecordCancellation(2, new PaymentShares(134m, 66m));
        purchase.CancelledQuantity.Should().Be(3);
        purchase.RemainingQuantity.Should().Be(0);
        purchase.UnitSupplyCostAmount.Should().Be(250000m);
        (purchase.RemainingQuantity * purchase.UnitSupplyCostAmount!.Value).Should().Be(0m);
        purchase.RefundedRegularInNoor.Should().Be(200m);
        purchase.RefundedGiftInNoor.Should().Be(100m);
    }

    [Fact]
    public void CartRecordActualCarrierCost_IsIdempotent_AndUpdatesWhenChanged()
    {
        var cart = Cart.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "ext-buyer-1",
            [new CartItemInput("prod-1", ProductItemType.Product, 1)],
            null,
            FinancialScope.TarheElahi);

        var t1 = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var t2 = new DateTime(2026, 12, 1, 11, 0, 0, DateTimeKind.Utc);

        var first = cart.RecordActualCarrierCost(250000m, "irr", t1);
        first.Changed.Should().BeTrue();
        first.OverwroteDifferentValue.Should().BeFalse();
        cart.ActualCarrierCostIrr.Should().Be(250000m);
        cart.ActualCarrierCostCurrency.Should().Be("IRR");
        cart.ActualCarrierCostRecordedAtUtc.Should().Be(t1);

        // Retry with same value -> no-op
        var retry = cart.RecordActualCarrierCost(250000m, "IRR", t2);
        retry.Changed.Should().BeFalse();
        retry.OverwroteDifferentValue.Should().BeFalse();
        cart.ActualCarrierCostRecordedAtUtc.Should().Be(t1);

        // Different value -> updates and reports previous value for structured logging
        var updated = cart.RecordActualCarrierCost(300000m, "IRR", t2);
        updated.Changed.Should().BeTrue();
        updated.OverwroteDifferentValue.Should().BeTrue();
        updated.PreviousCostIrr.Should().Be(250000m);
        updated.PreviousCurrency.Should().Be("IRR");
        cart.ActualCarrierCostIrr.Should().Be(300000m);
        cart.ActualCarrierCostRecordedAtUtc.Should().Be(t2);
    }

    [Fact]
    public void AdminFinancialReportsController_RequiresFinanceAdminPolicy_SeparateFromAdminRole()
    {
        var auth = typeof(AdminFinancialReportsController).GetCustomAttribute<AuthorizeAttribute>();
        auth.Should().NotBeNull();
        auth!.Policy.Should().Be(PolicyNames.RequireFinancialReportsView);

        var route = typeof(AdminFinancialReportsController).GetCustomAttribute<Microsoft.AspNetCore.Mvc.RouteAttribute>();
        route!.Template.Should().Be("api/admin/reports");

        var method = typeof(AdminFinancialReportsController).GetMethod(nameof(AdminFinancialReportsController.GetProductSalesLines));
        var getAttr = method!.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpGetAttribute>();
        getAttr!.Template.Should().Be("product-sales-lines");

        var margins = typeof(AdminFinancialReportsController).GetMethod(nameof(AdminFinancialReportsController.GetPhysicalOrderMargins));
        var marginsGet = margins!.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpGetAttribute>();
        marginsGet!.Template.Should().Be("physical-order-margins");
        margins!.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();

        var summary = typeof(AdminFinancialReportsController).GetMethod(nameof(AdminFinancialReportsController.GetSalesProfitSummary));
        var summaryGet = summary!.GetCustomAttribute<Microsoft.AspNetCore.Mvc.HttpGetAttribute>();
        summaryGet!.Template.Should().Be("sales-profit-summary");
        summary.GetCustomAttribute<AllowAnonymousAttribute>().Should().BeNull();

        // Verify FinanceAdmin role exists and is separate from Admin
        RoleNames.FinanceAdmin.Should().Be("FinanceAdmin");
        RoleConfiguration.FinanceAdminRoleId.Should().NotBe(RoleConfiguration.AdminRoleId);
        Permissions.Reports.FinancialView.Should().Be("Reports.Financial.View");
        PermissionConfiguration.ReportsFinancialViewPermissionId.Value.Should().NotBeEmpty();
    }

    [Fact]
    public void GetProductSalesLinesReportQueryValidator_ValidatesBounds()
    {
        var validator = new GetProductSalesLinesReportQueryValidator();
        validator.Validate(new GetProductSalesLinesReportQuery(new ProductSalesLinesFilter(Page: 1, PageSize: 100))).IsValid.Should().BeTrue();
        validator.Validate(new GetProductSalesLinesReportQuery(new ProductSalesLinesFilter(Page: 1, PageSize: 101))).IsValid.Should().BeFalse();
        validator.Validate(new GetProductSalesLinesReportQuery(new ProductSalesLinesFilter(
            FromUtc: new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
            ToUtc: new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc)))).IsValid.Should().BeFalse();
    }

    [Theory]
    [InlineData(100, 0, 0, 100)]
    [InlineData(80, 0, 80, 0)]
    [InlineData(100, 30, 20, 50)]
    public void ProductProfit_UsesPaidMinusRefunds_ForRegularGiftAndMixed(
        int paid, int refundedRegular, int refundedGift, int expectedNet)
    {
        var profit = PhysicalProductProfitCalculator.Compute(
            quantity: 1,
            cancelledQuantity: 0,
            paidAmountInNoor: paid,
            refundedRegularInNoor: refundedRegular,
            refundedGiftInNoor: refundedGift,
            unitSupplyCostAmount: 1000m,
            referenceRialPerNoor: 10m);

        profit.Status.Should().Be(PhysicalProductProfitCalculator.Calculated);
        profit.NetSalesInNoor.Should().Be(expectedNet);
        profit.NetSalesInIrr.Should().Be(expectedNet * 10m);
        profit.CogsInIrr.Should().Be(1000m);
        profit.ProductProfitInIrr.Should().Be(expectedNet * 10m - 1000m);
    }

    [Fact]
    public void ProductProfit_PreservesZeroSupplyCost_AndLeavesNullsNull()
    {
        var zero = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 0m, 10000m);
        zero.Status.Should().Be(PhysicalProductProfitCalculator.Calculated);
        zero.CogsInIrr.Should().Be(0m);
        zero.NetSalesInIrr.Should().Be(100000m);
        zero.ProductProfitInIrr.Should().Be(100000m);

        var missingCost = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, null, 10000m);
        missingCost.Status.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCost);
        missingCost.CogsInIrr.Should().BeNull();
        missingCost.ProductProfitInIrr.Should().BeNull();
        missingCost.NetSalesInIrr.Should().Be(100000m);

        var missingRate = PhysicalProductProfitCalculator.Compute(2, 0, 10m, 0m, 0m, 500m, null);
        missingRate.Status.Should().Be(PhysicalProductProfitCalculator.MissingReferenceRate);
        missingRate.CogsInIrr.Should().Be(1000m);
        missingRate.NetSalesInIrr.Should().BeNull();
        missingRate.ProductProfitInIrr.Should().BeNull();

        var missingBoth = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, null, null);
        missingBoth.Status.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCostAndReferenceRate);
        missingBoth.CogsInIrr.Should().BeNull();
        missingBoth.NetSalesInIrr.Should().BeNull();
        missingBoth.ProductProfitInIrr.Should().BeNull();
        missingBoth.NetSalesInNoor.Should().Be(10m);

        var negativeCost = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, -1m, 10000m);
        negativeCost.Status.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCost);
        negativeCost.ProductProfitInIrr.Should().BeNull();
    }

    [Fact]
    public void ProductProfit_PartialAndFullCancellation_DoNotRedistributeDiscounts()
    {
        var partial = PhysicalProductProfitCalculator.Compute(
            quantity: 2,
            cancelledQuantity: 1,
            paidAmountInNoor: 85m,
            refundedRegularInNoor: 40m,
            refundedGiftInNoor: 0m,
            unitSupplyCostAmount: 1000m,
            referenceRialPerNoor: 10m);
        partial.NetQuantity.Should().Be(1);
        partial.NetSalesInNoor.Should().Be(45m);
        partial.CogsInIrr.Should().Be(1000m);
        partial.ProductProfitInIrr.Should().Be(45m * 10m - 1000m);

        var full = PhysicalProductProfitCalculator.Compute(
            quantity: 2,
            cancelledQuantity: 2,
            paidAmountInNoor: 85m,
            refundedRegularInNoor: 60m,
            refundedGiftInNoor: 25m,
            unitSupplyCostAmount: 1000m,
            referenceRialPerNoor: 10m);
        full.NetQuantity.Should().Be(0);
        full.NetSalesInNoor.Should().Be(0m);
        full.CogsInIrr.Should().Be(0m);
        full.ProductProfitInIrr.Should().Be(0m);
    }

    [Fact]
    public void ProductProfit_SumsDiscountsWithoutReducingPaidAmount_AndKeepsNullDiscountNull()
    {
        var both = PhysicalProductProfitCalculator.Compute(
            1, 0, 85m, 0m, 0m, 1000m, 10m, giftAmountInNoor: 0m, itemDiscountInNoor: 5m, couponDiscountInNoor: 10m);
        both.TotalDiscountInNoor.Should().Be(15m);
        both.NetSalesInNoor.Should().Be(85m);
        both.ProductProfitInIrr.Should().Be(85m * 10m - 1000m);

        var missingCoupon = PhysicalProductProfitCalculator.Compute(1, 0, 85m, 0m, 0m, 1000m, 10m, 0m, 5m, null);
        missingCoupon.TotalDiscountInNoor.Should().BeNull();
        missingCoupon.NetItemDiscountInNoor.Should().Be(5m);
        missingCoupon.NetCouponDiscountInNoor.Should().Be(0m);
        missingCoupon.NetSalesInNoor.Should().Be(85m);

        var missingItem = PhysicalProductProfitCalculator.Compute(1, 0, 85m, 0m, 0m, 1000m, 10m, 0m, null, 10m);
        missingItem.TotalDiscountInNoor.Should().BeNull();
        missingItem.NetItemDiscountInNoor.Should().Be(0m);
        missingItem.NetCouponDiscountInNoor.Should().Be(10m);
        missingItem.NetSalesInNoor.Should().Be(85m);
    }

    [Fact]
    public void ProductProfit_GiftConsumption_DoesNotDoubleDeduct_ForMixedPartialAndFullGift()
    {
        var mixed = PhysicalProductProfitCalculator.Compute(
            1, 0, 100m, 0m, 0m, 100m, 10m, giftAmountInNoor: 30m, itemDiscountInNoor: 0m, couponDiscountInNoor: 0m);
        mixed.NetSalesInNoor.Should().Be(100m);
        mixed.ProductProfitInIrr.Should().Be(900m);
        mixed.NetGiftConsumedInNoor.Should().Be(30m);
        mixed.NetGiftConsumedInIrr.Should().Be(300m);
        mixed.ItemContributionAfterGiftInIrr.Should().Be(600m);
        mixed.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.CalculatedBeforeLogistics);
        mixed.MissingComponents.Should().BeEmpty();

        var partialGiftRefund = PhysicalProductProfitCalculator.Compute(1, 0, 100m, 0m, 10m, 100m, 10m, 30m, 0m, 0m);
        partialGiftRefund.NetSalesInNoor.Should().Be(90m);
        partialGiftRefund.ProductProfitInIrr.Should().Be(800m);
        partialGiftRefund.NetGiftConsumedInNoor.Should().Be(20m);
        partialGiftRefund.NetGiftConsumedInIrr.Should().Be(200m);
        partialGiftRefund.ItemContributionAfterGiftInIrr.Should().Be(600m);

        var fullGift = PhysicalProductProfitCalculator.Compute(1, 0, 40m, 0m, 0m, 100m, 10m, 40m, 0m, 0m);
        fullGift.NetGiftConsumedInNoor.Should().Be(40m);
        fullGift.ProductProfitInIrr.Should().Be(300m);
        fullGift.ItemContributionAfterGiftInIrr.Should().Be(-100m);

        var noGift = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 0m, 10000m, 0m, 0m, 0m);
        noGift.NetGiftConsumedInNoor.Should().Be(0m);
        noGift.NetGiftConsumedInIrr.Should().Be(0m);
        noGift.CogsInIrr.Should().Be(0m);
        noGift.ItemContributionAfterGiftInIrr.Should().Be(noGift.ProductProfitInIrr);
        noGift.Status.Should().Be(PhysicalProductProfitCalculator.Calculated);
    }

    [Fact]
    public void ProductProfit_RefundsAndClosedParcel_ChangeSalesWithoutInventingSupplyCost()
    {
        var beforeClose = PhysicalProductProfitCalculator.Compute(2, 0, 100m, 0m, 0m, 50m, 10m, 30m, 0m, 0m);
        var closedParcel = PhysicalProductProfitCalculator.Compute(2, 0, 100m, 30m, 10m, 50m, 10m, 30m, 0m, 0m);
        closedParcel.NetQuantity.Should().Be(beforeClose.NetQuantity).And.Be(2);
        closedParcel.CogsInIrr.Should().Be(beforeClose.CogsInIrr).And.Be(100m);
        closedParcel.NetSalesInNoor.Should().Be(60m);
        beforeClose.NetSalesInNoor.Should().Be(100m);
        closedParcel.NetGiftConsumedInNoor.Should().Be(20m);

        var partialRegular = PhysicalProductProfitCalculator.Compute(2, 1, 100m, 40m, 0m, 100m, 10m, 0m, 0m, 0m);
        partialRegular.NetQuantity.Should().Be(1);
        partialRegular.NetSalesInNoor.Should().Be(60m);
        partialRegular.CogsInIrr.Should().Be(100m);
        partialRegular.NetGiftConsumedInNoor.Should().Be(0m);
        partialRegular.ItemContributionAfterGiftInIrr.Should().Be(60m * 10m - 100m);

        var partialGift = PhysicalProductProfitCalculator.Compute(2, 1, 100m, 0m, 30m, 100m, 10m, 60m, 0m, 0m);
        partialGift.NetQuantity.Should().Be(1);
        partialGift.NetSalesInNoor.Should().Be(70m);
        partialGift.CogsInIrr.Should().Be(100m);
        partialGift.NetGiftConsumedInNoor.Should().Be(30m);
        partialGift.ItemContributionAfterGiftInIrr.Should().Be(70m * 10m - 100m - 300m);
    }

    [Fact]
    public void ProductProfit_CompletenessRequiresGiftAllocation_AndDoesNotCoerceNulls()
    {
        var legacy = PhysicalProductProfitCalculator.Compute(1, 0, 25m, 0m, 0m, null, null);
        legacy.Status.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCostAndReferenceRate);
        legacy.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.Incomplete);
        legacy.MissingComponents.Should().Equal(
            PhysicalProductProfitCalculator.SupplyCostComponent,
            PhysicalProductProfitCalculator.ReferenceRateComponent,
            PhysicalProductProfitCalculator.GiftAllocationComponent);
        legacy.TotalDiscountInNoor.Should().BeNull();
        legacy.NetGiftConsumedInNoor.Should().BeNull();
        legacy.NetGiftConsumedInIrr.Should().BeNull();
        legacy.CogsInIrr.Should().BeNull();
        legacy.NetSalesInIrr.Should().BeNull();
        legacy.ProductProfitInIrr.Should().BeNull();
        legacy.ItemContributionAfterGiftInIrr.Should().BeNull();
        legacy.NetSalesInNoor.Should().Be(25m);

        var negative = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, -1m, 10000m, 0m, 0m, 0m);
        negative.Status.Should().Be(PhysicalProductProfitCalculator.MissingSupplyCost);
        negative.CogsInIrr.Should().BeNull();
        negative.ProductProfitInIrr.Should().BeNull();
        negative.NetSalesInIrr.Should().Be(100000m);
        negative.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.SupplyCostComponent);

        var zero = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 0m, 10000m, 0m, 0m, 0m);
        zero.CogsInIrr.Should().Be(0m);
        zero.MissingComponents.Should().BeEmpty();
        zero.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.CalculatedBeforeLogistics);

        var missingRate = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 100m, null, 0m, 0m, 0m);
        missingRate.Status.Should().Be(PhysicalProductProfitCalculator.MissingReferenceRate);
        missingRate.CogsInIrr.Should().Be(100m);
        missingRate.NetGiftConsumedInNoor.Should().Be(0m);
        missingRate.NetGiftConsumedInIrr.Should().BeNull();
        missingRate.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.ReferenceRateComponent);

        var missingGiftOnly = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 100m, 10m, null, 0m, 0m);
        missingGiftOnly.Status.Should().Be(PhysicalProductProfitCalculator.Calculated);
        missingGiftOnly.ProductProfitInIrr.Should().Be(0m);
        missingGiftOnly.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.Incomplete);
        missingGiftOnly.NetGiftConsumedInNoor.Should().BeNull();
        missingGiftOnly.ProductProfitInNoor.Should().BeNull();
        missingGiftOnly.ItemContributionAfterGiftInIrr.Should().BeNull();
        missingGiftOnly.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.GiftAllocationComponent);
    }

    [Fact]
    public void OrderMargin_DoesNotMultiplyShipping_AndNullsTheOrderWhenAnyLineIsIncomplete()
    {
        var book = PhysicalProductProfitCalculator.Compute(2, 0, 84m, 0m, 0m, 2000m, 10000m, 30m, 10m, 6m);
        var pen = PhysicalProductProfitCalculator.Compute(1, 0, 36m, 0m, 0m, 0m, 10000m, 0m, 0m, 4m);
        var figures = PhysicalOrderMarginCalculator.Aggregate(
            new[] { book, pen },
            new PhysicalOrderLogistics(40m, 5m, 8m, null, null));

        figures.ItemCount.Should().Be(2);
        figures.TotalNetQuantity.Should().Be(3);
        figures.NetItemsSalesInNoor.Should().Be(120m);
        figures.NetItemsSalesInIrr.Should().Be(1_200_000m);
        figures.TotalDiscountInNoor.Should().Be(20m);
        figures.NetGiftConsumedInNoor.Should().Be(30m);
        figures.NetGiftConsumedInIrr.Should().Be(300_000m);
        figures.TotalCogsInIrr.Should().Be(4_000m);
        figures.ItemsProfitBeforeIncentivesInIrr.Should().Be(1_196_000m);
        figures.ItemsProfitInNoor.Should().Be(89.6m);
        figures.OrderContributionAfterGiftInIrr.Should().Be(896_000m);
        figures.OrderContributionAfterGiftInIrr.Should().Be(
            book.ItemContributionAfterGiftInIrr + pen.ItemContributionAfterGiftInIrr);
        figures.NetShippingRevenueInNoor.Should().Be(35m);
        figures.PackagingAmountInNoor.Should().Be(8m);
        figures.ActualCarrierCostIrr.Should().BeNull();
        figures.HasPhysicalShipmentWithZeroShippingRevenue.Should().BeFalse();
        figures.IsAdminFreeOrder.Should().BeFalse();
        figures.ProfitCompletenessStatus.Should().Be(PhysicalProductProfitCalculator.CalculatedBeforeLogistics);
        figures.MissingComponents.Should().BeEmpty();

        var refundedToZero = PhysicalOrderMarginCalculator.Aggregate(
            new[] { book, pen },
            new PhysicalOrderLogistics(40m, 40m, 8m, 250000m, null));
        refundedToZero.NetShippingRevenueInNoor.Should().Be(0m);
        refundedToZero.HasPhysicalShipmentWithZeroShippingRevenue.Should().BeFalse();
        refundedToZero.ActualCarrierCostIrr.Should().Be(250000m);
        refundedToZero.OrderContributionAfterGiftInIrr.Should().Be(figures.OrderContributionAfterGiftInIrr);

        var lowRate = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 0m, 10m, 0m, 0m, 0m);
        var highRate = PhysicalProductProfitCalculator.Compute(1, 0, 5m, 0m, 0m, 0m, 20m, 0m, 0m, 0m);
        var mixedRates = PhysicalOrderMarginCalculator.Aggregate(
            new[] { lowRate, highRate },
            new PhysicalOrderLogistics(99m, 0m, null, null, null));
        mixedRates.NetItemsSalesInIrr.Should().Be(200m);
        mixedRates.OrderContributionAfterGiftInIrr.Should().Be(200m);
        mixedRates.NetShippingRevenueInNoor.Should().Be(99m);

        var legacy = PhysicalProductProfitCalculator.Compute(1, 0, 25m, 0m, 0m, null, null);
        var blanked = PhysicalOrderMarginCalculator.Aggregate(
            new[] { book, legacy },
            new PhysicalOrderLogistics(0m, 0m, null, null, "هدیه"));
        blanked.NetItemsSalesInNoor.Should().Be(book.NetSalesInNoor + 25m);
        blanked.NetItemsSalesInIrr.Should().BeNull();
        blanked.TotalDiscountInNoor.Should().BeNull();
        blanked.NetGiftConsumedInNoor.Should().BeNull();
        blanked.NetGiftConsumedInIrr.Should().BeNull();
        blanked.TotalCogsInIrr.Should().BeNull();
        blanked.ItemsProfitBeforeIncentivesInIrr.Should().BeNull();
        blanked.OrderContributionAfterGiftInIrr.Should().BeNull();
        blanked.HasPhysicalShipmentWithZeroShippingRevenue.Should().BeTrue();
        blanked.IsAdminFreeOrder.Should().BeTrue();
        blanked.NetShippingRevenueInNoor.Should().Be(0m);
        blanked.MissingComponents.Should().Equal(
            PhysicalProductProfitCalculator.SupplyCostComponent,
            PhysicalProductProfitCalculator.ReferenceRateComponent,
            PhysicalProductProfitCalculator.GiftAllocationComponent);

        var missingDiscount = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 100m, 10m, 0m, null, null);
        var discountNull = PhysicalOrderMarginCalculator.Aggregate(
            new[] { pen, missingDiscount },
            new PhysicalOrderLogistics(15m, 0m, 1m, null, null));
        discountNull.TotalDiscountInNoor.Should().BeNull();
        discountNull.OrderContributionAfterGiftInIrr.Should().Be(
            pen.ItemContributionAfterGiftInIrr + missingDiscount.ItemContributionAfterGiftInIrr);
        discountNull.MissingComponents.Should().BeEmpty();

        var negative = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, -5m, 10000m, 0m, 0m, 0m);
        var negativeOrder = PhysicalOrderMarginCalculator.Aggregate(
            new[] { negative },
            new PhysicalOrderLogistics(12m, 0m, null, null, null));
        negativeOrder.TotalCogsInIrr.Should().BeNull();
        negativeOrder.NetItemsSalesInIrr.Should().Be(100_000m);
        negativeOrder.MissingComponents.Should().Equal(PhysicalProductProfitCalculator.SupplyCostComponent);

        var missingRate = PhysicalProductProfitCalculator.Compute(1, 0, 10m, 0m, 0m, 100m, null, 0m, 0m, 0m);
        var missingRateOrder = PhysicalOrderMarginCalculator.Aggregate(
            new[] { missingRate },
            new PhysicalOrderLogistics(12m, 0m, null, null, null));
        missingRateOrder.TotalCogsInIrr.Should().Be(100m);
        missingRateOrder.NetGiftConsumedInNoor.Should().Be(0m);
        missingRateOrder.NetGiftConsumedInIrr.Should().BeNull();
        missingRateOrder.NetItemsSalesInIrr.Should().BeNull();
        missingRateOrder.ItemsProfitBeforeIncentivesInIrr.Should().BeNull();
    }

    [Fact]
    public async Task GetPhysicalOrderMarginsReportQueryValidator_StopsOnFirstFailure_AndAllowsBlankScope()
    {
        var validator = new GetPhysicalOrderMarginsReportQueryValidator();
        (await validator.ValidateAsync(new GetPhysicalOrderMarginsReportQuery(new PhysicalOrderMarginsFilter())))
            .IsValid.Should().BeTrue();
        (await validator.ValidateAsync(new GetPhysicalOrderMarginsReportQuery(new PhysicalOrderMarginsFilter(ScopeId: "  "))))
            .IsValid.Should().BeTrue();
        (await validator.ValidateAsync(new GetPhysicalOrderMarginsReportQuery(
            new PhysicalOrderMarginsFilter(ScopeId: FinancialScope.BuyMoney)))).IsValid.Should().BeTrue();
        (await validator.ValidateAsync(new GetPhysicalOrderMarginsReportQuery(
            new PhysicalOrderMarginsFilter(ScopeId: "OTHER")))).IsValid.Should().BeFalse();
        (await validator.ValidateAsync(new GetPhysicalOrderMarginsReportQuery(new PhysicalOrderMarginsFilter(
            FromUtc: new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc),
            ToUtc: new DateTime(2026, 12, 2, 0, 0, 0, DateTimeKind.Utc))))).IsValid.Should().BeFalse();

        var stopped = await validator.ValidateAsync(new GetPhysicalOrderMarginsReportQuery(
            new PhysicalOrderMarginsFilter(Page: 0, PageSize: 500, ScopeId: "OTHER")));
        stopped.IsValid.Should().BeFalse();
        stopped.Errors.Should().ContainSingle();
    }

    [Fact]
    public void StaleCart_CannotBePaid_UntilItIsQuotedAgain()
    {
        var buyerId = Guid.NewGuid();
        var cart = QuotedProductCart(buyerId);
        cart.SalesSnapshotVersion.Should().Be(Cart.CurrentSalesSnapshotVersion);
        cart.CanFreezeSalesSnapshot().Should().BeTrue();

        typeof(Cart).GetProperty(nameof(Cart.SalesSnapshotVersion))!.SetValue(cart, 0);
        cart.CanFreezeSalesSnapshot().Should().BeFalse();

        var wallet = FundedWallet(buyerId);
        var act = () => CartPayment.Apply(cart, wallet.Provisioned, wallet.System, referenceRate: 10000m);
        act.Should().Throw<DomainException>().WithMessage(CartErrors.StaleQuote);
        cart.Status.Should().Be(CartStatus.Ready);

        var item = cart.Items.Single();
        typeof(Cart).GetProperty(nameof(Cart.SalesSnapshotVersion))!.SetValue(cart, Cart.CurrentSalesSnapshotVersion);
        typeof(CartItem).GetProperty(nameof(CartItem.ItemDiscountInNoor))!.SetValue(item, 0m);
        cart.CanFreezeSalesSnapshot().Should().BeFalse();
        act.Should().Throw<DomainException>();
        cart.Status.Should().Be(CartStatus.Ready);

        cart.Fail();
        cart.RecordSynchronization(true, null);
        cart.Reopen();
        cart.SalesSnapshotVersion.Should().Be(0);
        QuoteSingleProduct(cart, itemDiscountInNoor: 5m);
        cart.CanFreezeSalesSnapshot().Should().BeTrue();
        cart.Items.Single().ItemDiscountInNoor.Should().Be(5m);

        var paid = CartPayment.Apply(cart, wallet.Provisioned, wallet.System, referenceRate: 10000m);
        var purchase = paid.PhysicalPurchases.Single();
        purchase.ItemDiscountInNoor.Should().Be(5m);
        purchase.CouponDiscountInNoor.Should().Be(0m);
        purchase.UnitSupplyCostAmount.Should().Be(450000m);
        purchase.PaidAmountInNoor.Should().Be(45m);
        cart.Status.Should().Be(CartStatus.Paid);
    }

    [Fact]
    public void CustomerOrderDtos_DoNotExposeSupplyCostCarrierCostOrProductProfit()
    {
        var forbidden = new[]
        {
            "UnitSupplyCost", "SupplyCost", "PurchasePrice", "ProductProfit",
            "ActualCarrier", "Cogs", "ProfitCalculation"
        };
        foreach (var type in new[]
        {
            typeof(CartResponse),
            typeof(CartItemResponse),
            typeof(OrderDetails),
            typeof(OrderItem),
            typeof(MyOrderDetails),
            typeof(PurchaseReceipt),
            typeof(PurchaseCartSummary)
        })
        {
            type.GetProperties().Select(x => x.Name).Should().NotContain(
                name => forbidden.Any(token => name.Contains(token, StringComparison.OrdinalIgnoreCase)),
                $"{type.Name} must stay free of supply-cost and profit fields");
        }
    }

    private static Cart QuotedProductCart(Guid buyerId)
    {
        var cart = Cart.Create(
            Guid.NewGuid(),
            buyerId,
            "ext-buyer-1",
            [new CartItemInput("prod-1", ProductItemType.Product, 1)],
            null,
            FinancialScope.TarheElahi);
        QuoteSingleProduct(cart, itemDiscountInNoor: 5m);
        return cart;
    }

    private static void QuoteSingleProduct(Cart cart, decimal itemDiscountInNoor)
    {
        cart.SetQuote(
            [new CartQuoteItem(
                "prod-1", "کتاب", 50m, itemDiscountInNoor, 0m, 50m - itemDiscountInNoor,
                ProductItemType.Product, null, 1, null, 450000m, "IRR")],
            shippingAmountInNoor: 0m,
            shippingRuleLabel: null,
            shippingAddress: SampleAddress(),
            shippingOriginId: "ramsar",
            shippingOriginLabel: "رامسر",
            shippingOriginCityId: 573);
    }

    private static (ProvisionedUserWallet Provisioned, Account System) FundedWallet(Guid buyerId)
    {
        var userId = new UserId(buyerId);
        var account = Account.CreateUserAccount(userId, FinancialScope.TarheElahi);
        var wallet = Domain.Modules.Wallet.Wallets.Wallet.Create(account.Id, userId, FinancialScope.TarheElahi);
        wallet.Credit(500m, LedgerBalanceType.Regular);
        return (new ProvisionedUserWallet(account, wallet), Account.CreateSystemAccount(FinancialScope.TarheElahi));
    }
}
