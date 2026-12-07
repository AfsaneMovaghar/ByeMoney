using System.Reflection;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Queries.GetProductSalesLinesReport;
using ByeMoney.Application.Modules.Purchases.Reports.DTOs;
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
}
