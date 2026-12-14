using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.API.Contracts.Carts;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.UnitTests;

/// <summary>
/// آداپتور طرح الهی: نام عام قلم به قرارداد ثابت <c>carts/prepare</c> استرپی نگاشت می‌شود و
/// قاعدهٔ مخصوص کاتالوگ (والد فصل، تعداد دوره) فقط همین‌جا بررسی می‌شود.
/// </summary>
public sealed class CartPricingClientTests
{
    private static readonly Guid CartId = Guid.Parse("11111111-2222-3333-4444-555555555555");

    [Fact]
    public async Task CourseAndChapterOnlyCartUsesLegacyExternalCourseIdsShape()
    {
        var handler = new CapturingHandler(QuoteJson("""{"externalCourseId":"b","type":"course","title":"ب","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}"""));
        var client = Client(handler);

        await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null,
            [new CartItemInput("b"), new CartItemInput("a", ProductItemType.CourseChapter)]), default);

        using var body = JsonDocument.Parse(handler.Body!);
        body.RootElement.GetProperty("externalCourseIds").EnumerateArray().Select(x => x.GetString())
            .Should().Equal("a", "b");
        body.RootElement.TryGetProperty("items", out _).Should().BeFalse();
    }

    [Fact]
    public async Task ProductCartUsesTypedItemsShape()
    {
        var handler = new CapturingHandler(QuoteJson("""{"externalCourseId":"p","type":"product","title":"کالا","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":30,"quantity":3}""", FullAddressJson));
        var client = Client(handler);

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null,
            [new CartItemInput("p", ProductItemType.Product, 3)]), default);

        using var body = JsonDocument.Parse(handler.Body!);
        body.RootElement.TryGetProperty("externalCourseIds", out _).Should().BeFalse();
        var item = body.RootElement.GetProperty("items").EnumerateArray().Single();
        item.GetProperty("externalId").GetString().Should().Be("p");
        item.GetProperty("type").GetString().Should().Be("product");
        item.GetProperty("quantity").GetInt32().Should().Be(3);
        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Single().ExternalItemId.Should().Be("p");
        result.Value.Items.Single().Quantity.Should().Be(3);
    }

    [Theory]
    [InlineData("""{"externalCourseId":"c","type":"course_chapter","title":"فصل","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""")]
    [InlineData("""{"externalCourseId":"c","type":"course","parentExternalId":"parent","title":"دوره","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""")]
    [InlineData("""{"externalCourseId":"c","type":"course","quantity":2,"title":"دوره","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":20}""")]
    [InlineData("""{"externalCourseId":"c","type":"product","parentExternalId":"c","title":"کالا","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""")]
    [InlineData("""{"externalCourseId":"c","type":"product","parentExternalId":" c ","title":"کالا","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""")]
    [InlineData("""{"externalCourseId":"c","type":"product","parentExternalId":"   ","title":"کالا","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""")]
    [InlineData("""{"type":"course","title":"دوره","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""")]
    public async Task QuoteViolatingTarhElahiCatalogShapeIsInvalid(string itemJson)
    {
        var client = Client(new CapturingHandler(QuoteJson(itemJson)));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CartErrorCodes.Invalid);
    }

    private const string ProductItemJson = """{"externalCourseId":"p","type":"product","title":"Book","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""";
    private const string FullAddressJson = """ "addressSnapshot":{"province":"P","city":"C","cityDocumentId":"city-c","postalCode":null,"fullAddress":"Street 1","recipientName":"R","recipientPhone":"09120000000"},"addressVersion":"abc123","shippingOriginId":"ramsar","shippingOriginLabel":"رامسر" """;

    [Fact]
    public async Task ProductQuoteCarriesAddressSnapshotAndVersion()
    {
        var client = Client(new CapturingHandler(QuoteJson(ProductItemJson, FullAddressJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 1)]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.ShippingAddress.Should().Be(
            new ShippingAddress("abc123", "P", "C", null, "Street 1", "R", "09120000000", "city-c"));
        result.Value.ShippingOriginId.Should().Be("ramsar");
        result.Value.ShippingOriginLabel.Should().Be("رامسر");
        result.Value.ShippingOriginCityId.Should().BeNull();
    }

    [Fact]
    public async Task ProductQuoteReadsOptionalOriginCityId()
    {
        var client = Client(new CapturingHandler(QuoteJson(
            ProductItemJson,
            FullAddressJson + """ ,"shippingOriginCityId":573""")));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 1)]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.ShippingOriginCityId.Should().Be(573);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData(""" ,"requestPostexPackaging":false""", false)]
    [InlineData(""" ,"requestPostexPackaging":true""", true)]
    [InlineData(""" ,"requestPostexPackaging":null""", false)]
    public async Task ProductQuoteReadsOptionalRequestPostexPackaging(string extraJson, bool expected)
    {
        var client = Client(new CapturingHandler(QuoteJson(
            ProductItemJson,
            FullAddressJson + extraJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 1)]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequestPostexPackaging.Should().Be(expected);
    }

    [Fact]
    public async Task CourseOnlyQuoteIgnoresRequestPostexPackaging()
    {
        const string courseJson = """{"externalCourseId":"c","type":"course","title":"Course","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""";
        var client = Client(new CapturingHandler(QuoteJson(
            courseJson,
            FullAddressJson + """ ,"requestPostexPackaging":true""")));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.RequestPostexPackaging.Should().BeFalse();
    }

    [Theory]
    [InlineData("")]
    [InlineData(""" "addressSnapshot":null,"addressVersion":null """)]
    [InlineData(""" "addressSnapshot":{"province":"P","city":"C","fullAddress":"Street 1","recipientName":"R","recipientPhone":"09120000000"},"addressVersion":null,"shippingOriginId":"ramsar" """)]
    [InlineData(""" "addressSnapshot":{"province":"P","city":" ","fullAddress":"Street 1","recipientName":"R","recipientPhone":"09120000000"},"addressVersion":"abc123","shippingOriginId":"ramsar" """)]
    [InlineData(""" "addressSnapshot":{"province":"P","city":"C","fullAddress":"Street 1","recipientName":"R"},"addressVersion":"abc123","shippingOriginId":"ramsar" """)]
    [InlineData(""" "addressSnapshot":{"province":"P","city":"C","postalCode":null,"fullAddress":"Street 1","recipientName":"R","recipientPhone":"09120000000"},"addressVersion":"abc123","shippingOriginId":"ramsar" """)]
    [InlineData(""" "addressSnapshot":{"province":"P","city":"C","cityDocumentId":" ","postalCode":null,"fullAddress":"Street 1","recipientName":"R","recipientPhone":"09120000000"},"addressVersion":"abc123","shippingOriginId":"ramsar" """)]
    [InlineData(""" "addressSnapshot":{"province":"P","city":"C","postalCode":null,"fullAddress":"Street 1","recipientName":"R","recipientPhone":"09120000000"},"addressVersion":"abc123" """)]
    public async Task ProductQuoteWithoutCompleteAddressVersionOrOriginIsInvalid(string addressJson)
    {
        var client = Client(new CapturingHandler(QuoteJson(ProductItemJson, addressJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 1)]), default);

        result.IsFailure.Should().BeTrue();
        result.ErrorCode.Should().Be(CartErrorCodes.Invalid);
    }

    [Fact]
    public async Task CourseOnlyQuoteIgnoresAddressSnapshot()
    {
        const string courseJson = """{"externalCourseId":"c","type":"course","title":"Course","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10}""";
        var client = Client(new CapturingHandler(QuoteJson(courseJson, FullAddressJson)));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.ShippingAddress.Should().BeNull();
        result.Value.ShippingOriginId.Should().BeNull();
        result.Value.ShippingOriginLabel.Should().BeNull();
    }

    [Fact]
    public async Task ProductQuoteCarriesFrozenParcelFacts()
    {
        const string productWithParcel = """{"externalCourseId":"p","type":"product","title":"Book","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10,"parcel":{"weightGrams":750,"lengthCm":15,"widthCm":10,"heightCm":20,"declaredValueIrr":60000000,"isFragile":true,"boxTypeId":5}}""";
        var client = Client(new CapturingHandler(QuoteJson(productWithParcel, FullAddressJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 1)]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Single().Parcel.Should().Be(
            new ParcelFacts(750, 15, 10, 20, 60_000_000, true, 5));
    }

    [Fact]
    public async Task ProductVariantQuoteCarriesParentExternalIdAndParcelFacts()
    {
        const string variantId = "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d";
        const string variantItem = """{"externalCourseId":"9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d","type":"product","parentExternalId":"prod-cheese","quantity":2,"title":"پنیر محلی - ۲ کیلویی","basePriceInNoor":200,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":400,"unitSupplyCostAmount":900000,"unitSupplyCostCurrency":"IRR","parcel":{"weightGrams":4000,"lengthCm":20,"widthCm":15,"heightCm":20,"declaredValueIrr":40000000,"isFragile":false,"boxTypeId":6}}""";
        var client = Client(new CapturingHandler(QuoteJson(variantItem, FullAddressJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput(variantId, ProductItemType.Product, 2)]), default);

        result.IsSuccess.Should().BeTrue();
        var item = result.Value.Items.Single();
        item.ExternalItemId.Should().Be(variantId);
        item.ParentExternalId.Should().Be("prod-cheese");
        item.Title.Should().Be("پنیر محلی - ۲ کیلویی");
        item.Quantity.Should().Be(2);
        item.UnitSupplyCostAmount.Should().Be(900000);
        item.UnitSupplyCostCurrency.Should().Be("IRR");
        item.Parcel.Should().Be(new ParcelFacts(4000, 20, 15, 20, 40_000_000, false, 6));
    }

    [Theory]
    [InlineData("""{"weightGrams":0,"lengthCm":15,"widthCm":10,"heightCm":20,"declaredValueIrr":60000000,"isFragile":true,"boxTypeId":5}""")]
    [InlineData("""{"weightGrams":750,"lengthCm":15,"widthCm":10,"heightCm":20,"declaredValueIrr":null,"isFragile":true,"boxTypeId":5}""")]
    [InlineData("""{"weightGrams":750,"lengthCm":15,"widthCm":10,"declaredValueIrr":60000000,"isFragile":true,"boxTypeId":5}""")]
    [InlineData("""{"weightGrams":750,"lengthCm":15,"widthCm":10,"heightCm":20,"declaredValueIrr":60000000,"isFragile":true}""")]
    [InlineData("""{"weightGrams":750,"lengthCm":15,"widthCm":10,"heightCm":20,"declaredValueIrr":60000000,"isFragile":true,"boxTypeId":13}""")]
    public async Task IncompleteProductParcelIsNotMapped(string parcelJson)
    {
        var item = $$"""{"externalCourseId":"p","type":"product","title":"Book","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10,"parcel":{{parcelJson}}}""";
        var client = Client(new CapturingHandler(QuoteJson(item, FullAddressJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 1)]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Single().Parcel.Should().BeNull();
    }

    [Fact]
    public async Task CourseQuoteIgnoresParcelFactors()
    {
        const string courseJson = """{"externalCourseId":"c","type":"course","title":"Course","basePriceInNoor":10,"itemDiscountInNoor":0,"couponDiscountInNoor":0,"priceInNoor":10,"parcel":{"weightGrams":750,"lengthCm":15,"widthCm":10,"heightCm":20,"declaredValueIrr":60000000,"isFragile":true,"boxTypeId":5}}""";
        var client = Client(new CapturingHandler(QuoteJson(courseJson)));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.IsSuccess.Should().BeTrue();
        result.Value.Items.Single().Parcel.Should().BeNull();
    }

    [Fact]
    public void DomainAcceptsGenericParentButRejectsSelfParent()
    {
        var cart = Cart.Create(Guid.NewGuid(), Guid.NewGuid(), "buyer", [new CartItemInput("x", ProductItemType.Product)], null, FinancialScope.TarheElahi);
        var selfParent = new CartQuoteItem("x", "کالا", 10, 0, 0, 10, ProductItemType.Product, "x");

        var act = () => cart.SetQuote([selfParent]);

        act.Should().Throw<ArgumentException>();
        cart.SetQuote(
            [selfParent with { ParentExternalId = "bundle" }],
            shippingOriginId: "ramsar");
        cart.Items.Single().ParentExternalId.Should().Be("bundle");
        cart.ShippingOriginId.Should().Be("ramsar");
    }

    [Fact]
    public async Task PrepareStockLineErrorKeepsItemReasonAndAvailableQuantity()
    {
        const string body = """{"code":"CART_UNAVAILABLE","error":"x","lineError":{"externalId":"p","type":"product","quantity":3,"reason":"INSUFFICIENT_STOCK","availableQuantity":1}}""";
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null,
            [new CartItemInput("p", ProductItemType.Product, 3)]), default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.StockUnavailable);
        result.ErrorMessage.Should().Be(CartErrors.InsufficientStock(1));
        ((ICartStockFailure)result).LineError.Should().Be(new CartLineError("p", CartStockReasons.InsufficientStock, 1));
    }

    [Fact]
    public async Task CheckOutOfStockLineErrorIsStockFailure()
    {
        const string body = """{"code":"CART_UNAVAILABLE","error":"x","lineError":{"externalId":"p","type":"product","quantity":1,"reason":"OUT_OF_STOCK","availableQuantity":0}}""";
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.TransitionAsync(new CartTransitionRequest(CartId, "buyer"), "check", default);

        result.ErrorCode.Should().Be(CartErrorCodes.StockUnavailable);
        result.ErrorMessage.Should().Be(CartErrors.OutOfStock);
        ((ICartStockFailure)result).LineError.Should().Be(new CartLineError("p", CartStockReasons.OutOfStock, 0));
    }

    [Theory]
    [InlineData("prepare", "MISSING_BOX", "جعبهٔ «شمش» برای ارسال تعیین نشده است.")]
    [InlineData("check", "MISSING_WEIGHT", "وزن «سکه» برای ارسال ثبت نشده است.")]
    public async Task ParcelGapStaysConflictAndKeepsTheItemMessage(string action, string reason, string message)
    {
        var body = "{\"code\":\"CART_CONFLICT\",\"error\":\"" + message
            + "\",\"lineError\":{\"externalId\":\"p\",\"type\":\"product\",\"quantity\":2,\"reason\":\""
            + reason + "\"}}";
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = action == "prepare"
            ? await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 2)]), default)
            : await client.TransitionAsync(new CartTransitionRequest(CartId, "buyer"), "check", default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        result.ErrorMessage.Should().Be(message);
        result.Should().NotBeAssignableTo<ICartStockFailure>();
        var line = ((ICartConflictLineFailure)result).LineError;
        line.ExternalId.Should().Be("p");
        line.Type.Should().Be("product");
        line.Quantity.Should().Be(2);
        line.Reason.Should().Be(reason);
        line.AvailableQuantity.Should().BeNull();

        var copied = CartFailureCopy.Copy<CartResponse>(result);
        copied.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        copied.ErrorMessage.Should().Be(message);
        ((ICartConflictLineFailure)copied).LineError.Should().Be(line);

        var http = CartHttpResults.From(copied);
        var objectResult = http.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var response = objectResult.Value.Should().BeOfType<CartErrorResponse>().Subject;
        response.Code.Should().Be(CartErrorCodes.Conflict);
        response.Error.Should().Be(message);
        response.LineError.Should().Be(line);
    }

    [Theory]
    [InlineData("CART_SHIPPING_UNAVAILABLE", "برآورد هزینهٔ ارسال از پستکس ممکن نیست. هیچ سرویس دهنده پستی امکان ارسال این مرسوله را ندارد")]
    [InlineData("CART_CONFLICT", "حداقل دو کالا در سبد از مبدأهای متفاوت هستند.")]
    public async Task ConflictWithoutLineErrorForwardsActionableMessage(string wireCode, string message)
    {
        var body = $$"""{"code":"{{wireCode}}","error":"{{message}}"}""";
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("p", ProductItemType.Product, 2)]), default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        result.ErrorMessage.Should().Be(message);
        result.Should().NotBeAssignableTo<ICartStockFailure>();
        result.Should().NotBeAssignableTo<ICartConflictLineFailure>();

        var copied = CartFailureCopy.Copy<CartResponse>(result);
        copied.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        copied.ErrorMessage.Should().Be(message);

        var http = CartHttpResults.From(copied);
        var objectResult = http.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var response = objectResult.Value.Should().BeOfType<CartErrorResponse>().Subject;
        response.Code.Should().Be(CartErrorCodes.Conflict);
        response.Error.Should().Be(message);
        response.LineError.Should().BeNull();
        response.Reason.Should().BeNull();
    }

    [Fact]
    public async Task ConflictWithReasonForwardsReasonThroughCopyAndHttpResult()
    {
        const string message = "این دوره در سبد موجود است.";
        const string reason = "CHAPTER_PARENT_COURSE_IN_CART";
        const string body = """{"code":"CART_CONFLICT","error":"این دوره در سبد موجود است.","reason":"CHAPTER_PARENT_COURSE_IN_CART"}""";
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.PrepareAsync(
            new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("ch-1")]), default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        result.ErrorMessage.Should().Be(message);
        result.Should().NotBeAssignableTo<ICartConflictLineFailure>();
        ((ICartConflictReasonFailure)result).Reason.Should().Be(reason);

        var copied = CartFailureCopy.Copy<CartResponse>(result);
        var http = CartHttpResults.From(copied);
        var objectResult = http.Should().BeOfType<ObjectResult>().Subject;
        objectResult.StatusCode.Should().Be(StatusCodes.Status409Conflict);
        var response = objectResult.Value.Should().BeOfType<CartErrorResponse>().Subject;
        response.Code.Should().Be(CartErrorCodes.Conflict);
        response.Error.Should().Be(message);
        response.LineError.Should().BeNull();
        response.Reason.Should().Be(reason);
    }

    [Fact]
    public async Task ConflictWithNonStockLineErrorForwardsMessageAndLineError()
    {
        const string message = "فروش این دوره متوقف شده است.";
        const string body = """{"code":"CART_CONFLICT","error":"فروش این دوره متوقف شده است.","lineError":{"externalId":"c","type":"course","quantity":1,"reason":"SALE_STOPPED"}}""";
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        result.ErrorMessage.Should().Be(message);
        var line = ((ICartConflictLineFailure)result).LineError;
        line.Should().Be(new CartLineError("c", "SALE_STOPPED", Type: "course", Quantity: 1));
    }

    [Theory]
    [InlineData("""{"code":"CART_CONFLICT","error":"x"}""")]
    [InlineData("""{"code":"CART_UNAVAILABLE","error":"x","lineError":{"externalId":"c","type":"course","quantity":1,"reason":"ALREADY_OWNED"}}""")]
    [InlineData("""{"code":"CART_UNAVAILABLE","error":"x","lineError":{"externalId":"p","reason":"INSUFFICIENT_STOCK"}}""")]
    [InlineData("""{"code":"CART_UNAVAILABLE","error":"x","lineError":{"reason":"OUT_OF_STOCK","availableQuantity":0}}""")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task OtherConflictsStayGenericConflict(string body)
    {
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        result.Should().NotBeAssignableTo<ICartStockFailure>();
    }

    [Theory]
    [InlineData("""{"code":"CART_CONFLICT","error":"   "}""")]
    [InlineData("""{"code":"CART_CONFLICT"}""")]
    [InlineData("not json")]
    [InlineData("")]
    public async Task EmptyOrMalformedConflictFallsBackToGenericConflictMessage(string body)
    {
        var client = Client(new CapturingHandler(body, HttpStatusCode.Conflict));

        var result = await client.PrepareAsync(new CartQuoteRequest(CartId, "buyer", null, [new CartItemInput("c")]), default);

        result.Status.Should().Be(ResultStatus.Conflict);
        result.ErrorCode.Should().Be(CartErrorCodes.Conflict);
        result.ErrorMessage.Should().Be(CartErrors.Conflict);
    }

    private static CartPricingClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://strapi.test/") });

    private static string QuoteJson(string itemJson, string extraJson = "")
    {
        var extra = string.IsNullOrEmpty(extraJson) ? string.Empty : "," + extraJson;
        return $$"""{"cartId":"{{CartId}}","buyerExternalUserId":"buyer","couponCode":null,"items":[{{itemJson}}]""" + extra + "}";
    }

    private sealed class CapturingHandler(string responseJson, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Body { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(status)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            };
        }
    }
}
