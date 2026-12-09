using System.Reflection;
using ByeMoney.API.Controllers;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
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
