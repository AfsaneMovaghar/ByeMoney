using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Application.Modules.Purchases.Commands.PrepareCart;
using ByeMoney.Application.Modules.Purchases.History.DTOs;
using ByeMoney.Application.Modules.Purchases.History.Services;
using ByeMoney.Application.Modules.Purchases.Orders.DTOs;
using ByeMoney.Application.Modules.Purchases.Orders.Services;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Wallets;
using ByeMoney.Domain.Resources;
using FluentAssertions;

namespace ByeMoney.UnitTests;

public sealed class PhysicalProductCartFinancialTests
{
    [Fact]
    public void MixedCartPaymentWithQuantityAndShipping_BalancesLedgerAndDebitsExactTotal()
    {
        var buyer = new UserId(Guid.NewGuid());
        var userAccount = Account.CreateUserAccount(buyer, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, buyer, FinancialScope.TarheElahi);
        wallet.ApplyCredit(1000m);
        var systemAccount = Account.CreateSystemAccount(FinancialScope.TarheElahi);

        var cartId = Guid.NewGuid();
        var cart = Cart.Create(cartId, buyer.Value, "buyer-ext-1", [
            new CartItemInput("course-1", ProductItemType.Course, 1),
            new CartItemInput("product-1", ProductItemType.Product, 2)
        ], "DISCOUNT", FinancialScope.TarheElahi);

        // Course: unit 100, itemDiscount 10, couponDiscount 10 => paid 80
        // Product: unit 50, qty 2 => lineTotal 100, itemDiscount 20, couponDiscount 10 => paid 70
        // Shipping: 25
        // OriginalTotal: 100 + 2 * 50 = 200
        // ItemDiscount: 30, CouponDiscount: 20, Shipping: 25
        // Cart.Total: 200 - 30 - 20 + 25 = 175
        // Allocations: 80 + 70 = 150. Allocations (150) + Shipping (25) == 175
        cart.SetQuote([
            new CartQuoteItem("course-1", "دوره آموزشی", 100m, 10m, 10m, 80m, ProductItemType.Course, null, 1),
            new CartQuoteItem("product-1", "کتاب فیزیکی", 50m, 20m, 10m, 70m, ProductItemType.Product, null, 2)
        ], shippingAmountInNoor: 25m);

        cart.OriginalTotal.Should().Be(200m);
        cart.Total.Should().Be(175m);
        cart.ShippingAmountInNoor.Should().Be(25m);
        cart.Items.Select(x => x.AllocatedAmountInNoor).Should().Equal(80m, 70m);
        (cart.Items.Sum(x => x.AllocatedAmountInNoor) + cart.ShippingAmountInNoor).Should().Be(cart.Total);

        var payment = CartPayment.Apply(cart, new ProvisionedUserWallet(userAccount, wallet), systemAccount);

        wallet.WithdrawableBalance.Should().Be(825m);
        cart.Status.Should().Be(CartStatus.Paid);

        // Verify CoursePurchase
        payment.Purchases.Should().HaveCount(1);
        var coursePurchase = payment.Purchases.Single();
        coursePurchase.Snapshot.ExternalProductId.Should().Be("course-1");
        coursePurchase.Snapshot.PriceInNoorAtPurchaseTime.Should().Be(80m);
        coursePurchase.CartId.Should().Be(cartId);

        // Verify PhysicalProductPurchase
        payment.PhysicalPurchases.Should().HaveCount(1);
        var physicalPurchase = payment.PhysicalPurchases.Single();
        physicalPurchase.ExternalProductId.Should().Be("product-1");
        physicalPurchase.ProductTitle.Should().Be("کتاب فیزیکی");
        physicalPurchase.Quantity.Should().Be(2);
        physicalPurchase.UnitPriceInNoor.Should().Be(50m);
        physicalPurchase.PaidAmountInNoor.Should().Be(70m);
        physicalPurchase.CartId.Should().Be(cartId);
        physicalPurchase.LedgerTransactionId.Should().Be(cartId);

        // هر قلم و ارسال جفت ثبت جداگانه دارد و جمع بدهی دقیقاً برابر کل پرداخت است
        payment.LedgerEntries.Should().HaveCount(6);
        payment.LedgerEntries.Sum(e => e.Amount).Should().Be(0m);
        payment.LedgerEntries.Where(e => e.Amount < 0).Sum(e => e.Amount).Should().Be(-cart.Total);
        payment.LedgerEntries.Should().OnlyContain(e => e.TransactionId == cartId);
        DebitOf(payment, coursePurchase.Id.ToString()).Should().Be(80m);
        DebitOf(payment, physicalPurchase.Id.ToString()).Should().Be(70m);
        DebitOf(payment, cartId.ToString()).Should().Be(25m);
        coursePurchase.RegularAmountInNoor.Should().Be(80m);
        coursePurchase.GiftAmountInNoor.Should().Be(0m);
        physicalPurchase.RegularAmountInNoor.Should().Be(70m);
        physicalPurchase.GiftAmountInNoor.Should().Be(0m);
    }

    [Fact]
    public void ProductParcelFactsAreFrozenOnCartAndPurchase()
    {
        var buyer = new UserId(Guid.NewGuid());
        var userAccount = Account.CreateUserAccount(buyer, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, buyer, FinancialScope.TarheElahi);
        wallet.ApplyCredit(100m);
        var systemAccount = Account.CreateSystemAccount(FinancialScope.TarheElahi);
        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-ext-parcel", [
            new CartItemInput("book", ProductItemType.Product, 2)
        ], null, FinancialScope.TarheElahi);
        var parcel = new ParcelFacts(750, 15, 10, 20, 60_000_000, true, 5);
        cart.SetQuote([
            new CartQuoteItem("book", "Book", 50m, 0m, 0m, 100m, ProductItemType.Product, null, 2, parcel)
        ], shippingAmountInNoor: 0m);

        var payment = CartPayment.Apply(cart, new ProvisionedUserWallet(userAccount, wallet), systemAccount);

        cart.Items.Single().Parcel.Should().Be(parcel);
        payment.PhysicalPurchases.Single().Parcel.Should().Be(parcel);
    }

    private static decimal DebitOf(CartPaymentRecords payment, string referenceId) =>
        -payment.LedgerEntries.Where(e => e.ReferenceId == referenceId && e.Amount < 0).Sum(e => e.Amount);

    [Fact]
    public void FreeItemsWithPositiveShipping_IsNotFreeAndDebitsShippingAmount()
    {
        var buyer = new UserId(Guid.NewGuid());
        var userAccount = Account.CreateUserAccount(buyer, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, buyer, FinancialScope.TarheElahi);
        wallet.ApplyCredit(100m);
        var systemAccount = Account.CreateSystemAccount(FinancialScope.TarheElahi);

        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-ext-2", [
            new CartItemInput("product-gift", ProductItemType.Product, 1)
        ], "100OFF", FinancialScope.TarheElahi);

        // 100% discount on item, but shipping fee is 30
        cart.SetQuote([
            new CartQuoteItem("product-gift", "هدیه", 50m, 50m, 0m, 0m, ProductItemType.Product, null, 1)
        ], shippingAmountInNoor: 30m);

        cart.Total.Should().Be(30m);

        var payment = CartPayment.Apply(cart, new ProvisionedUserWallet(userAccount, wallet), systemAccount);

        wallet.WithdrawableBalance.Should().Be(70m);
        payment.PhysicalPurchases.Should().HaveCount(1);
        payment.PhysicalPurchases.Single().PaidAmountInNoor.Should().Be(0m);
        payment.PhysicalPurchases.Single().Quantity.Should().Be(1);

        // Debits exactly shipping amount
        payment.LedgerEntries.Should().HaveCount(2);
        payment.LedgerEntries.Single(e => e.Amount < 0).Amount.Should().Be(-30m);
        payment.LedgerEntries.Single(e => e.Amount > 0).Amount.Should().Be(30m);
    }

    [Fact]
    public void ZeroTotalCartWithZeroShipping_HasNoLedgerOrDebit()
    {
        var buyer = new UserId(Guid.NewGuid());
        var userAccount = Account.CreateUserAccount(buyer, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, buyer, FinancialScope.TarheElahi);
        wallet.ApplyCredit(50m);

        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-ext-3", [
            new CartItemInput("product-free", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);

        cart.SetQuote([
            new CartQuoteItem("product-free", "رایگان", 0m, 0m, 0m, 0m, ProductItemType.Product, null, 1)
        ], shippingAmountInNoor: 0m);

        cart.Total.Should().Be(0m);

        var payment = CartPayment.Apply(cart, new ProvisionedUserWallet(userAccount, wallet), system: null);

        wallet.WithdrawableBalance.Should().Be(50m);
        payment.LedgerEntries.Should().BeEmpty();
        payment.PhysicalPurchases.Should().HaveCount(1);
        payment.PhysicalPurchases.Single().LedgerTransactionId.Should().Be(cart.Id);
    }

    [Fact]
    public void PhysicalProductPurchase_MarkFree_OnPaidProduct_ThrowsDomainException()
    {
        var product = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), Guid.NewGuid(), UserId.New(), "prod-1", "کتاب", 1, 100m, 100m, FinancialScope.TarheElahi);

        var act = () => product.MarkFree(Guid.NewGuid());

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void PhysicalProductPurchase_MarkFree_WithEmptyGuid_ThrowsDomainException()
    {
        var product = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), Guid.NewGuid(), UserId.New(), "prod-free", "هدیه", 1, 0m, 0m, FinancialScope.TarheElahi);

        var act = () => product.MarkFree(Guid.Empty);

        act.Should().Throw<DomainException>();
    }

    [Fact]
    public void ChangedQuantity_ChangesCartIdentityAndMatchesFails()
    {
        var buyer = Guid.NewGuid();
        var cartId = Guid.NewGuid();

        var cart = Cart.Create(cartId, buyer, "buyer-ext-4", [
            new CartItemInput("product-x", ProductItemType.Product, 2)
        ], null, FinancialScope.TarheElahi);

        // Matches with same quantity
        cart.Matches([new CartItemInput("product-x", ProductItemType.Product, 2)], null).Should().BeTrue();

        // Mismatches with changed quantity
        cart.Matches([new CartItemInput("product-x", ProductItemType.Product, 1)], null).Should().BeFalse();

        // Mismatches with changed coupon
        cart.Matches([new CartItemInput("product-x", ProductItemType.Product, 2)], "COUPON").Should().BeFalse();
    }

    [Fact]
    public void DuplicateProductInCart_MustBeAggregatedIntoSingleRow()
    {
        var validator = new PrepareCartValidator();
        var duplicateCommand = new PrepareCartCommand(Guid.NewGuid(), Items: [
            new CartItemInput("product-1", ProductItemType.Product, 1),
            new CartItemInput("product-1", ProductItemType.Product, 2)
        ]);

        var result = validator.Validate(duplicateCommand);
        result.IsValid.Should().BeFalse();

        var cart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer-1", [
            new CartItemInput("product-1", ProductItemType.Product, 1),
            new CartItemInput("product-2", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);

        // Quote with duplicate items throws ArgumentException
        Action setDuplicateQuote = () => cart.SetQuote([
            new CartQuoteItem("product-1", "کالا ۱", 10m, 0m, 0m, 10m, ProductItemType.Product, null, 1),
            new CartQuoteItem("product-1", "کالا ۱ تکراری", 10m, 0m, 0m, 10m, ProductItemType.Product, null, 1)
        ]);

        setDuplicateQuote.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void PhysicalProductPurchase_AllowsRepeatPurchaseBySameBuyer()
    {
        var buyer = new UserId(Guid.NewGuid());
        var p1 = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), Guid.NewGuid(), buyer, "prod-repeat", "کتاب تکراری", 1, 100m, 100m, FinancialScope.TarheElahi);

        var p2 = PhysicalProductPurchase.Create(PhysicalProductPurchaseId.New(), Guid.NewGuid(), buyer, "prod-repeat", "کتاب تکراری", 3, 100m, 300m, FinancialScope.TarheElahi);

        p1.BuyerId.Should().Be(buyer);
        p2.BuyerId.Should().Be(buyer);
        p1.ExternalProductId.Should().Be(p2.ExternalProductId);
        p1.Id.Should().NotBe(p2.Id);
    }

    [Fact]
    public void AllocationsPlusShippingMismatchWithTotal_ThrowsAndPreventsDebit()
    {
        var buyer = new UserId(Guid.NewGuid());
        var userAccount = Account.CreateUserAccount(buyer, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, buyer, FinancialScope.TarheElahi);
        wallet.ApplyCredit(1000m);
        var systemAccount = Account.CreateSystemAccount(FinancialScope.TarheElahi);

        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-ext-err", [
            new CartItemInput("product-err", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);

        // PriceInNoor arithmetic broken: LineTotal (100) - ItemDiscount(0) - CouponDiscount(0) != PriceInNoor(80)
        Action invalidPrice = () => cart.SetQuote([
            new CartQuoteItem("product-err", "کالا", 100m, 0m, 0m, 80m, ProductItemType.Product, null, 1)
        ], shippingAmountInNoor: 10m);

        invalidPrice.Should().Throw<ArgumentException>();
        wallet.WithdrawableBalance.Should().Be(1000m); // untouched
    }

    [Fact]
    public void ShippingRuleLabelIsRecordedAndExposedOnCart()
    {
        var buyer = new UserId(Guid.NewGuid());
        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-ext-label", [
            new CartItemInput("product-label", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);

        cart.SetQuote([
            new CartQuoteItem("product-label", "کتاب", 100m, 0m, 0m, 100m, ProductItemType.Product, null, 1)
        ], shippingAmountInNoor: 20m, shippingRuleLabel: "ارسال ثابت سراسری");

        cart.ShippingAmountInNoor.Should().Be(20m);
        cart.ShippingRuleLabel.Should().Be("ارسال ثابت سراسری");
    }

    [Fact]
    public void PhysicalProductPurchaseReceipt_ComputesCorrectBaseAmountAndDiscounts()
    {
        var buyer = new UserId(Guid.NewGuid());
        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-ext-receipt", [
            new CartItemInput("product-book", ProductItemType.Product, 3)
        ], "OFFER", FinancialScope.TarheElahi);

        // 3 items * 50 = 150 base. Discounts: 30 item discount, 20 coupon discount => 100 paid
        cart.SetQuote([
            new CartQuoteItem("product-book", "کتاب فیزیکی", 50m, 30m, 20m, 100m, ProductItemType.Product, null, 3)
        ], shippingAmountInNoor: 15m, shippingRuleLabel: "ارسال ویژه");

        var physicalId = PhysicalProductPurchaseId.New();
        var physical = PhysicalProductPurchase.Create(physicalId, cart.Id, buyer, "product-book", "کتاب فیزیکی", 3, 50m, 100m, FinancialScope.TarheElahi);
        physical.MarkDebited(cart.Id);

        var receiptData = new PurchaseReceiptData(null, cart, physical);
        var receipt = PurchaseHistoryMapping.ToReceipt(receiptData);

        receipt.PurchaseId.Should().Be(physicalId.Value);
        receipt.CartId.Should().Be(cart.Id);
        receipt.TransactionId.Should().Be(cart.Id);
        receipt.ExternalItemId.Should().Be("product-book");
        receipt.ItemTitle.Should().Be("کتاب فیزیکی");
        receipt.BaseAmountInNoor.Should().Be(150m);
        receipt.DiscountAmountInNoor.Should().Be(50m);
        receipt.FinalAmountInNoor.Should().Be(100m);
        receipt.CouponCode.Should().Be("OFFER");
        receipt.FinancialStatus.Should().Be("Paid");
        receipt.DeliveryStatus.Should().Be("Pending");
        receipt.ItemType.Should().Be("Product");
        receipt.CartSummary.Should().NotBeNull();
        receipt.CartSummary!.OriginalTotalInNoor.Should().Be(150m);
        receipt.CartSummary.FinalAmountInNoor.Should().Be(cart.Total);
    }

    [Fact]
    public void PurchaseListItem_MapsPhysicalProductType()
    {
        var row = new PurchaseReadRow(
            Guid.NewGuid(),
            Guid.NewGuid(),
            "کالای آزمایشی",
            200m,
            DateTime.UtcNow,
            CoursePurchaseStatus.Debited,
            "user-ext",
            "علی",
            "محمدی",
            ProductItemType.Product);

        var item = PurchaseHistoryMapping.ToListItem(row);

        item.ItemType.Should().Be("Product");
        item.FinancialStatus.Should().Be("Paid");
        item.DeliveryStatus.Should().Be("Pending");
        item.FinalAmountInNoor.Should().Be(200m);
    }

    [Theory]
    [InlineData("course", ProductItemType.Course)]
    [InlineData("Course", ProductItemType.Course)]
    [InlineData("course_chapter", ProductItemType.CourseChapter)]
    [InlineData("CourseChapter", ProductItemType.CourseChapter)]
    [InlineData("chapter", ProductItemType.CourseChapter)]
    [InlineData("product", ProductItemType.Product)]
    [InlineData("Product", ProductItemType.Product)]
    public void CartItemInput_DeserializesTypeFromString(string typeString, ProductItemType expected)
    {
        var json = $"{{\"externalId\":\"test-id\",\"type\":\"{typeString}\",\"quantity\":2}}";
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var item = System.Text.Json.JsonSerializer.Deserialize<CartItemInput>(json, options);

        item.Should().NotBeNull();
        item!.ExternalId.Should().Be("test-id");
        item.Type.Should().Be(expected);
        item.Quantity.Should().Be(2);
    }

    [Fact]
    public void PrepareCartRequest_DeserializesFrontendPayloadSuccessfully()
    {
        var json = """
        {
            "cartId": "11111111-2222-3333-4444-555555555555",
            "items": [
                {
                    "externalId": "chap-123",
                    "type": "course_chapter",
                    "quantity": 1
                },
                {
                    "externalId": "prod-456",
                    "type": "product",
                    "quantity": 3
                }
            ],
            "couponCode": "OFF10"
        }
        """;
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var request = System.Text.Json.JsonSerializer.Deserialize<ByeMoney.API.Contracts.Carts.PrepareCartRequest>(json, options);

        request.Should().NotBeNull();
        request!.CartId.Should().Be(Guid.Parse("11111111-2222-3333-4444-555555555555"));
        request.Items.Should().HaveCount(2);
        request.Items![0].ExternalId.Should().Be("chap-123");
        request.Items[0].Type.Should().Be(ProductItemType.CourseChapter);
        request.Items[0].Quantity.Should().Be(1);
        request.Items[1].ExternalId.Should().Be("prod-456");
        request.Items[1].Type.Should().Be(ProductItemType.Product);
        request.Items[1].Quantity.Should().Be(3);
        request.CouponCode.Should().Be("OFF10");
    }

    [Theory]
    [InlineData("prod-1", "prod-1")]
    [InlineData("prod-1", " prod-1 ")]
    [InlineData("prod-1", "   ")]
    [InlineData("prod-1", "")]
    public void PhysicalProductPurchaseCreate_RejectsInvalidOrSelfEqualExternalParentId(
        string externalProductId,
        string invalidParentId)
    {
        var act = () => PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(),
            Guid.NewGuid(),
            UserId.New(),
            externalProductId,
            "کالا",
            1,
            100m,
            100m,
            FinancialScope.TarheElahi,
            externalParentId: invalidParentId);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ProductSnapshot_InvalidItemTypeOrParent);
    }

    [Fact]
    public void PhysicalProductPurchaseCreate_RejectsTooLongExternalParentId()
    {
        var tooLongParent = new string('p', ProductParentRule.MaxParentIdLength + 1);
        var act = () => PhysicalProductPurchase.Create(
            PhysicalProductPurchaseId.New(),
            Guid.NewGuid(),
            UserId.New(),
            "prod-1",
            "کالا",
            1,
            100m,
            100m,
            FinancialScope.TarheElahi,
            externalParentId: tooLongParent);

        act.Should().Throw<DomainException>()
            .WithMessage(DomainErrors.ProductSnapshot_InvalidItemTypeOrParent);
    }

    [Fact]
    public void CartPayment_CopiesExternalParentIdForVariant_AndLeavesNullForStandaloneProduct()
    {
        var buyer = UserId.New();
        var userAccount = Account.CreateUserAccount(buyer, FinancialScope.TarheElahi);
        var wallet = Wallet.Create(userAccount.Id, buyer, FinancialScope.TarheElahi);
        wallet.ApplyCredit(500m);
        var systemAccount = Account.CreateSystemAccount(FinancialScope.TarheElahi);

        var cart = Cart.Create(Guid.NewGuid(), buyer.Value, "buyer-variant", [
            new CartItemInput("variant-2kg", ProductItemType.Product, 1),
            new CartItemInput("standalone-1", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);

        cart.SetQuote([
            new CartQuoteItem("variant-2kg", "پنیر - ۲ کیلویی", 200m, 0m, 0m, 200m, ProductItemType.Product, "parent-cheese", 1),
            new CartQuoteItem("standalone-1", "کره محلی", 100m, 0m, 0m, 100m, ProductItemType.Product, null, 1)
        ], shippingAmountInNoor: 0m);

        var payment = CartPayment.Apply(cart, new ProvisionedUserWallet(userAccount, wallet), systemAccount);

        var variantPurchase = payment.PhysicalPurchases.Single(p => p.ExternalProductId == "variant-2kg");
        var standalonePurchase = payment.PhysicalPurchases.Single(p => p.ExternalProductId == "standalone-1");
        variantPurchase.ExternalParentId.Should().Be("parent-cheese");
        standalonePurchase.ExternalParentId.Should().BeNull();

        var variantReceipt = PurchaseHistoryMapping.ToReceipt(new PurchaseReceiptData(null, cart, variantPurchase));
        var standaloneReceipt = PurchaseHistoryMapping.ToReceipt(new PurchaseReceiptData(null, cart, standalonePurchase));
        variantReceipt.ParentExternalId.Should().Be("parent-cheese");
        standaloneReceipt.ParentExternalId.Should().BeNull();

        // OrderMapping & OrderReceiptMapping read ExternalParentId directly from PhysicalProductPurchase even without CartItem.ParentExternalId
        var cartWithoutParentOnItems = Cart.Create(cart.Id, buyer.Value, "buyer-variant", [
            new CartItemInput("variant-2kg", ProductItemType.Product, 1),
            new CartItemInput("standalone-1", ProductItemType.Product, 1)
        ], null, FinancialScope.TarheElahi);
        cartWithoutParentOnItems.SetQuote([
            new CartQuoteItem("variant-2kg", "پنیر - ۲ کیلویی", 200m, 0m, 0m, 200m, ProductItemType.Product, null, 1),
            new CartQuoteItem("standalone-1", "کره محلی", 100m, 0m, 0m, 100m, ProductItemType.Product, null, 1)
        ], shippingAmountInNoor: 0m);
        cartWithoutParentOnItems.MarkPaid();
        var snapshot = new OrderSnapshot(
            [cartWithoutParentOnItems],
            [],
            [],
            [],
            [variantPurchase, standalonePurchase],
            []);

        var order = OrderMapping.Build(snapshot).Single().Details;
        order.Items.Single(x => x.ExternalItemId == "variant-2kg").ParentExternalId.Should().Be("parent-cheese");
        order.Items.Single(x => x.ExternalItemId == "standalone-1").ParentExternalId.Should().BeNull();
    }
}

