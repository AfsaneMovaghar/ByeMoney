using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;

namespace ByeMoney.UnitTests;

public sealed class CartFactsClientTests
{
    private static readonly CartItemInput CourseItem = new("course-1", ProductItemType.Course, 1);
    private static readonly CartItemInput ChapterItem = new("chapter-1", ProductItemType.CourseChapter, 1);
    private static readonly CartItemInput ProductA = new("prod-a", ProductItemType.Product, 2);
    private static readonly CartItemInput ProductB = new("prod-b", ProductItemType.Product, 1);

    private static object ValidAddressJson() => new
    {
        province = "آذربایجان شرقی",
        city = "تبریز",
        postalCode = "5136812345",
        fullAddress = "خیابان آزادی",
        recipientName = "علی رضایی",
        recipientPhone = "09120000000",
        cityDocumentId = "city-doc-1"
    };

    private static object ValidParcelJson(int weightGrams = 500, bool? isFragile = false, int boxTypeId = 4) => new
    {
        weightGrams,
        lengthCm = 20,
        widthCm = 15,
        heightCm = 10,
        isFragile,
        boxTypeId
    };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        public string? LastPath { get; private set; }
        public string? LastBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastPath = request.RequestUri?.AbsolutePath;
            LastBody = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(cancellationToken);
            return handler(request);
        }
    }

    private static (CartFactsClient Client, StubHandler Handler) CreateClient(
        HttpStatusCode status,
        object payload)
    {
        var json = JsonSerializer.Serialize(payload);
        var handler = new StubHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://strapi.local/") };
        return (new CartFactsClient(http), handler);
    }

    private static (CartFactsClient Client, StubHandler Handler) CreateThrowingClient(Exception exception)
    {
        var handler = new StubHandler(_ => throw exception);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://strapi.local/") };
        return (new CartFactsClient(http), handler);
    }

    private static object SingleProductPreviewPayload(
        object? addressSnapshot,
        string? addressVersion,
        string? destinationCityCode,
        object? parcel = null,
        decimal? unitSupplyCostAmount = null,
        string? unitSupplyCostCurrency = null) => new
    {
        contractVersion = "facts-v1",
        route = "Cart",
        couponCode = (string?)null,
        addressVersion,
        addressSnapshot,
        destinationCityCode,
        groups = new object[]
        {
            new
            {
                groupKey = "origin:tabriz",
                reservationId = (Guid?)null,
                shippingOriginId = "tabriz",
                shippingOriginLabel = "تبریز",
                items = new object[]
                {
                    new
                    {
                        type = "product",
                        externalId = "prod-a",
                        parentExternalId = (string?)null,
                        title = "کالا",
                        quantity = 1,
                        basePriceInNoor = 100,
                        itemDiscountInNoor = 0,
                        couponDiscountInNoor = 0,
                        netAmountInNoor = 100,
                        unitSupplyCostAmount,
                        unitSupplyCostCurrency,
                        parcel = parcel ?? ValidParcelJson()
                    }
                },
                totals = new
                {
                    originalTotalInNoor = 100,
                    itemDiscountInNoor = 0,
                    couponDiscountInNoor = 0,
                    goodsSubtotalAfterItemDiscountInNoor = 100,
                    netTotalInNoor = 100
                }
            }
        },
        totals = new
        {
            originalTotalInNoor = 100,
            itemDiscountInNoor = 0,
            couponDiscountInNoor = 0,
            goodsSubtotalAfterItemDiscountInNoor = 100,
            netTotalInNoor = 100
        }
    };

    [Fact]
    public async Task PreviewAsync_ValidBatchWithTwoOriginsAndDigital_MapsFactsWithoutCarrierFields()
    {
        var payload = new
        {
            contractVersion = "facts-v1",
            route = "Batch",
            couponCode = "SAVE10",
            addressVersion = "v2",
            addressSnapshot = ValidAddressJson(),
            destinationCityCode = "1024",
            groups = new object[]
            {
                new
                {
                    groupKey = "digital",
                    reservationId = (Guid?)null,
                    shippingOriginId = (string?)null,
                    shippingOriginLabel = (string?)null,
                    items = new object[]
                    {
                        new
                        {
                            type = "course",
                            externalId = "course-1",
                            parentExternalId = (string?)null,
                            title = "دوره اول",
                            quantity = 1,
                            basePriceInNoor = 100,
                            itemDiscountInNoor = 0,
                            couponDiscountInNoor = 10,
                            netAmountInNoor = 90,
                            unitSupplyCostAmount = (decimal?)null,
                            unitSupplyCostCurrency = (string?)null,
                            parcel = (object?)null
                        }
                    },
                    totals = new
                    {
                        originalTotalInNoor = 100,
                        itemDiscountInNoor = 0,
                        couponDiscountInNoor = 10,
                        goodsSubtotalAfterItemDiscountInNoor = 100,
                        netTotalInNoor = 90
                    }
                },
                new
                {
                    groupKey = "origin:tabriz",
                    reservationId = (Guid?)null,
                    shippingOriginId = "tabriz",
                    shippingOriginLabel = "انبار تبریز",
                    items = new object[]
                    {
                        new
                        {
                            type = "product",
                            externalId = "prod-a",
                            parentExternalId = (string?)null,
                            title = "روغن زرد شرق",
                            quantity = 2,
                            basePriceInNoor = 50,
                            itemDiscountInNoor = 10,
                            couponDiscountInNoor = 5,
                            netAmountInNoor = 85,
                            unitSupplyCostAmount = 120000m,
                            unitSupplyCostCurrency = "irr",
                            parcel = ValidParcelJson(1000)
                        }
                    },
                    totals = new
                    {
                        originalTotalInNoor = 100,
                        itemDiscountInNoor = 10,
                        couponDiscountInNoor = 5,
                        goodsSubtotalAfterItemDiscountInNoor = 90,
                        netTotalInNoor = 85
                    }
                },
                new
                {
                    groupKey = "origin:bejestan",
                    reservationId = (Guid?)null,
                    shippingOriginId = "bejestan",
                    shippingOriginLabel = "انبار بجستان",
                    items = new object[]
                    {
                        new
                        {
                            type = "product",
                            externalId = "prod-b",
                            parentExternalId = (string?)null,
                            title = "زعفران",
                            quantity = 1,
                            basePriceInNoor = 80,
                            itemDiscountInNoor = 0,
                            couponDiscountInNoor = 0,
                            netAmountInNoor = 80,
                            unitSupplyCostAmount = (decimal?)null,
                            unitSupplyCostCurrency = (string?)null,
                            parcel = ValidParcelJson(200)
                        }
                    },
                    totals = new
                    {
                        originalTotalInNoor = 80,
                        itemDiscountInNoor = 0,
                        couponDiscountInNoor = 0,
                        goodsSubtotalAfterItemDiscountInNoor = 80,
                        netTotalInNoor = 80
                    }
                }
            },
            totals = new
            {
                originalTotalInNoor = 280,
                itemDiscountInNoor = 10,
                couponDiscountInNoor = 15,
                goodsSubtotalAfterItemDiscountInNoor = 270,
                netTotalInNoor = 255
            }
        };

        var (client, handler) = CreateClient(HttpStatusCode.OK, payload);
        var result = await client.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [CourseItem, ProductA, ProductB], " save10 "),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("/api/integrations/byemoney/v1/cart-facts/preview", handler.LastPath);
        Assert.Equal("Batch", result.Value.Route);
        Assert.Equal("1024", result.Value.DestinationCityCode);
        Assert.Equal(3, result.Value.Groups.Count);
        Assert.Equal("IRR", result.Value.Groups[1].Items[0].UnitSupplyCostCurrency);
        Assert.Equal(1000, result.Value.Groups[1].Items[0].Parcel!.WeightGrams);
    }

    [Fact]
    public async Task PreviewAsync_PhysicalWithMissingOrPartialAddress_SucceedsMatchingStrapi()
    {
        var (noAddrClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(null, null, null));
        var noAddrResult = await noAddrClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);

        Assert.True(noAddrResult.IsSuccess);
        Assert.Null(noAddrResult.Value.AddressSnapshot);
        Assert.Null(noAddrResult.Value.AddressVersion);
        Assert.Null(noAddrResult.Value.DestinationCityCode);

        var (partialClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(ValidAddressJson(), null, "1024"));
        var partialResult = await partialClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);

        Assert.True(partialResult.IsSuccess);
        Assert.NotNull(partialResult.Value.AddressSnapshot);
        Assert.Null(partialResult.Value.AddressVersion);
        Assert.Equal("1024", partialResult.Value.DestinationCityCode);

        var (noCodeClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(ValidAddressJson(), "v1", null));
        var noCodeResult = await noCodeClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);

        Assert.True(noCodeResult.IsSuccess);
        Assert.Null(noCodeResult.Value.DestinationCityCode);
    }

    [Fact]
    public async Task PreviewAsync_InvalidParcelOrSupplyCost_ReturnsInvalid()
    {
        var (nullFragileClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(ValidAddressJson(), "v1", "1024", ValidParcelJson(isFragile: null)));
        var nullFragile = await nullFragileClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);
        Assert.False(nullFragile.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, nullFragile.ErrorCode);

        var (badBoxClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(ValidAddressJson(), "v1", "1024", ValidParcelJson(boxTypeId: 13)));
        var badBox = await badBoxClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);
        Assert.False(badBox.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, badBox.ErrorCode);

        var (badCurrencyClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(ValidAddressJson(), "v1", "1024", unitSupplyCostAmount: 100m, unitSupplyCostCurrency: "USD"));
        var badCurrency = await badCurrencyClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);
        Assert.False(badCurrency.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, badCurrency.ErrorCode);

        var (negSupplyClient, _) = CreateClient(
            HttpStatusCode.OK,
            SingleProductPreviewPayload(ValidAddressJson(), "v1", "1024", unitSupplyCostAmount: -1m, unitSupplyCostCurrency: "IRR"));
        var negSupply = await negSupplyClient.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("prod-a", ProductItemType.Product, 1)]),
            CancellationToken.None);
        Assert.False(negSupply.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, negSupply.ErrorCode);
    }

    [Fact]
    public async Task PrepareSingleAsync_ValidMixedCartAndCommittedChapter_MapCorrectly()
    {
        var cartId = Guid.NewGuid();
        var payload = new
        {
            contractVersion = "facts-v1",
            cartId,
            reservationId = cartId,
            buyerExternalUserId = "user-1",
            state = "committed",
            expiresAtUtc = "2026-12-27T15:00:00Z",
            couponCode = (string?)null,
            addressVersion = "v1",
            addressSnapshot = ValidAddressJson(),
            destinationCityCode = "1024",
            shippingOriginId = "tabriz",
            shippingOriginLabel = "انبار تبریز",
            items = new object[]
            {
                new
                {
                    type = "course_chapter",
                    externalId = "chapter-1",
                    parentExternalId = "course-parent",
                    title = "فصل اول",
                    quantity = 1,
                    basePriceInNoor = 100,
                    itemDiscountInNoor = 0,
                    couponDiscountInNoor = 0,
                    netAmountInNoor = 100,
                    parcel = (object?)null
                },
                new
                {
                    type = "product",
                    externalId = "prod-a",
                    parentExternalId = (string?)null,
                    title = "محصول",
                    quantity = 2,
                    basePriceInNoor = 50,
                    itemDiscountInNoor = 10,
                    couponDiscountInNoor = 0,
                    netAmountInNoor = 90,
                    parcel = ValidParcelJson(750)
                }
            },
            totals = new
            {
                originalTotalInNoor = 200,
                itemDiscountInNoor = 10,
                couponDiscountInNoor = 0,
                goodsSubtotalAfterItemDiscountInNoor = 190,
                netTotalInNoor = 190
            }
        };

        var (client, handler) = CreateClient(HttpStatusCode.OK, payload);
        var result = await client.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [ChapterItem, ProductA]),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("/api/integrations/byemoney/v1/carts/facts/prepare", handler.LastPath);
        Assert.Equal("committed", result.Value.State);
        Assert.Equal(DateTimeKind.Utc, result.Value.ExpiresAtUtc.Kind);
        Assert.Equal("tabriz", result.Value.ShippingOriginId);
        Assert.Equal("1024", result.Value.DestinationCityCode);
    }

    [Fact]
    public async Task PrepareSingleAsync_MissingDestinationCityCodeOrMismatchedItems_ReturnsInvalid()
    {
        var cartId = Guid.NewGuid();
        var missingCodePayload = new
        {
            contractVersion = "facts-v1",
            cartId,
            reservationId = cartId,
            buyerExternalUserId = "user-1",
            state = "reserved",
            expiresAtUtc = "2026-12-27T15:00:00Z",
            couponCode = (string?)null,
            addressVersion = "v1",
            addressSnapshot = ValidAddressJson(),
            destinationCityCode = (string?)null,
            shippingOriginId = "tabriz",
            shippingOriginLabel = "تبریز",
            items = new object[]
            {
                new
                {
                    type = "product",
                    externalId = "prod-a",
                    parentExternalId = (string?)null,
                    title = "محصول",
                    quantity = 2,
                    basePriceInNoor = 50,
                    itemDiscountInNoor = 0,
                    couponDiscountInNoor = 0,
                    netAmountInNoor = 100,
                    parcel = ValidParcelJson()
                }
            },
            totals = new
            {
                originalTotalInNoor = 100,
                itemDiscountInNoor = 0,
                couponDiscountInNoor = 0,
                goodsSubtotalAfterItemDiscountInNoor = 100,
                netTotalInNoor = 100
            }
        };

        var (missingCodeClient, _) = CreateClient(HttpStatusCode.OK, missingCodePayload);
        var missingCodeResult = await missingCodeClient.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [ProductA]),
            CancellationToken.None);
        Assert.False(missingCodeResult.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, missingCodeResult.ErrorCode);

        var mismatchedPayload = new
        {
            contractVersion = "facts-v1",
            cartId,
            reservationId = cartId,
            buyerExternalUserId = "user-1",
            state = "reserved",
            expiresAtUtc = "2026-12-27T15:00:00Z",
            couponCode = "OTHER",
            addressVersion = (string?)null,
            addressSnapshot = (object?)null,
            destinationCityCode = (string?)null,
            shippingOriginId = (string?)null,
            shippingOriginLabel = (string?)null,
            items = new object[]
            {
                new
                {
                    type = "course",
                    externalId = "course-1",
                    parentExternalId = (string?)null,
                    title = "دوره",
                    quantity = 1,
                    basePriceInNoor = 100,
                    itemDiscountInNoor = 0,
                    couponDiscountInNoor = 0,
                    netAmountInNoor = 100,
                    parcel = (object?)null
                }
            },
            totals = new
            {
                originalTotalInNoor = 100,
                itemDiscountInNoor = 0,
                couponDiscountInNoor = 0,
                goodsSubtotalAfterItemDiscountInNoor = 100,
                netTotalInNoor = 100
            }
        };

        var (mismatchClient, _) = CreateClient(HttpStatusCode.OK, mismatchedPayload);
        var mismatchResult = await mismatchClient.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [CourseItem], "SAVE10"),
            CancellationToken.None);
        Assert.False(mismatchResult.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, mismatchResult.ErrorCode);
    }

    [Fact]
    public async Task PrepareSingleAsync_SingleErrors_MapStockParcelReasonAndUnauthorized()
    {
        var cartId = Guid.NewGuid();
        var (stockClient, _) = CreateClient(HttpStatusCode.Conflict, new
        {
            code = "CART_UNAVAILABLE",
            error = "موجودی کافی نیست",
            lineError = new
            {
                externalId = "prod-a",
                type = "product",
                quantity = 2,
                reason = CartStockReasons.InsufficientStock,
                availableQuantity = 1
            }
        });
        var stockResult = await stockClient.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [ProductA]),
            CancellationToken.None);
        Assert.False(stockResult.IsSuccess);
        Assert.Equal(CartErrorCodes.StockUnavailable, stockResult.ErrorCode);
        var stockFailure = Assert.IsAssignableFrom<ICartStockFailure>(stockResult);
        Assert.Equal(1, stockFailure.LineError.AvailableQuantity);

        var (parcelClient, _) = CreateClient(HttpStatusCode.Conflict, new
        {
            code = "CART_CONFLICT",
            error = "جعبه تنظیم نشده",
            reason = CartParcelReasons.MissingBox,
            lineError = new
            {
                externalId = "prod-a",
                type = "product",
                quantity = 2,
                reason = CartParcelReasons.MissingBox
            }
        });
        var parcelResult = await parcelClient.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [ProductA]),
            CancellationToken.None);
        Assert.False(parcelResult.IsSuccess);
        Assert.Equal(ResultStatus.Conflict, parcelResult.Status);
        var lineFailure = Assert.IsAssignableFrom<ICartConflictLineFailure>(parcelResult);
        Assert.Equal(CartParcelReasons.MissingBox, lineFailure.LineError.Reason);

        var (authClient, _) = CreateClient(HttpStatusCode.Unauthorized, new { error = "unauthorized" });
        var authResult = await authClient.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [CourseItem]),
            CancellationToken.None);
        Assert.False(authResult.IsSuccess);
        Assert.Equal(CartErrorCodes.ServiceUnauthorized, authResult.ErrorCode);
    }

    [Fact]
    public async Task PrepareSingleAsync_NonUtcExpiresAtUtc_ReturnsInvalid()
    {
        var cartId = Guid.NewGuid();
        var payload = new
        {
            contractVersion = "facts-v1",
            cartId,
            reservationId = cartId,
            buyerExternalUserId = "user-1",
            state = "reserved",
            expiresAtUtc = "2026-12-27T15:00:00+03:30",
            couponCode = (string?)null,
            addressVersion = (string?)null,
            addressSnapshot = (object?)null,
            destinationCityCode = (string?)null,
            shippingOriginId = (string?)null,
            shippingOriginLabel = (string?)null,
            items = new object[]
            {
                new
                {
                    type = "course",
                    externalId = "course-1",
                    parentExternalId = (string?)null,
                    title = "دوره",
                    quantity = 1,
                    basePriceInNoor = 100,
                    itemDiscountInNoor = 0,
                    couponDiscountInNoor = 0,
                    netAmountInNoor = 100,
                    parcel = (object?)null
                }
            },
            totals = new
            {
                originalTotalInNoor = 100,
                itemDiscountInNoor = 0,
                couponDiscountInNoor = 0,
                goodsSubtotalAfterItemDiscountInNoor = 100,
                netTotalInNoor = 100
            }
        };

        var (client, _) = CreateClient(HttpStatusCode.OK, payload);
        var result = await client.PrepareSingleAsync(
            new CartFactsPrepareRequest(cartId, "user-1", [CourseItem]),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, result.ErrorCode);
    }

    [Fact]
    public async Task PrepareBatchAsync_ValidResponse_ReturnsReservationIdsAndQuoteVersion()
    {
        var batchId = Guid.NewGuid();
        var quoteVersion = Guid.NewGuid();
        var resA = Guid.NewGuid();
        var resB = Guid.NewGuid();
        var payload = new
        {
            contractVersion = "batch-facts-v1",
            reservationSetId = batchId,
            buyerExternalUserId = "user-1",
            state = "reserved",
            quoteVersion,
            expiresAtUtc = "2026-12-27T16:00:00+00:00",
            couponCode = (string?)null,
            addressVersion = "v1",
            addressSnapshot = ValidAddressJson(),
            destinationCityCode = "1024",
            groups = new object[]
            {
                new
                {
                    groupKey = "origin:a",
                    reservationId = resA,
                    shippingOriginId = "a",
                    shippingOriginLabel = "مبدأ الف",
                    items = new object[]
                    {
                        new
                        {
                            type = "product",
                            externalId = "prod-a",
                            parentExternalId = (string?)null,
                            title = "الف",
                            quantity = 2,
                            basePriceInNoor = 50,
                            itemDiscountInNoor = 0,
                            couponDiscountInNoor = 0,
                            netAmountInNoor = 100,
                            parcel = ValidParcelJson()
                        }
                    },
                    totals = new
                    {
                        originalTotalInNoor = 100,
                        itemDiscountInNoor = 0,
                        couponDiscountInNoor = 0,
                        goodsSubtotalAfterItemDiscountInNoor = 100,
                        netTotalInNoor = 100
                    }
                },
                new
                {
                    groupKey = "origin:b",
                    reservationId = resB,
                    shippingOriginId = "b",
                    shippingOriginLabel = "مبدأ ب",
                    items = new object[]
                    {
                        new
                        {
                            type = "product",
                            externalId = "prod-b",
                            parentExternalId = (string?)null,
                            title = "ب",
                            quantity = 1,
                            basePriceInNoor = 200,
                            itemDiscountInNoor = 0,
                            couponDiscountInNoor = 0,
                            netAmountInNoor = 200,
                            parcel = ValidParcelJson()
                        }
                    },
                    totals = new
                    {
                        originalTotalInNoor = 200,
                        itemDiscountInNoor = 0,
                        couponDiscountInNoor = 0,
                        goodsSubtotalAfterItemDiscountInNoor = 200,
                        netTotalInNoor = 200
                    }
                }
            },
            totals = new
            {
                originalTotalInNoor = 300,
                itemDiscountInNoor = 0,
                couponDiscountInNoor = 0,
                goodsSubtotalAfterItemDiscountInNoor = 300,
                netTotalInNoor = 300
            }
        };

        var (client, handler) = CreateClient(HttpStatusCode.OK, payload);
        var result = await client.PrepareBatchAsync(
            new BatchCartFactsPrepareRequest(
                batchId,
                "user-1",
                [ProductA, ProductB],
                null,
                new DateTime(2026, 12, 27, 16, 30, 0, DateTimeKind.Utc)),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("/api/integrations/byemoney/v1/cart-reservations/facts/prepare", handler.LastPath);
        Assert.Equal(quoteVersion, result.Value.QuoteVersion);
        Assert.Equal(resA, result.Value.Groups[0].ReservationId);
        Assert.Equal(resB, result.Value.Groups[1].ReservationId);
    }

    [Fact]
    public async Task PrepareBatchAsync_ConflictAndServiceErrors_MapStatusAndCode()
    {
        var batchId = Guid.NewGuid();
        var req = new BatchCartFactsPrepareRequest(
            batchId,
            "user-1",
            [ProductA, ProductB],
            null,
            new DateTime(2026, 12, 27, 16, 30, 0, DateTimeKind.Utc));

        var (conflictClient, _) = CreateClient(HttpStatusCode.Conflict, new
        {
            code = "ROUTE_CHANGED",
            error = "مسیر خرید تغییر کرده است.",
            batchId,
            lines = new object[]
            {
                new
                {
                    type = "product",
                    externalId = "prod-a",
                    groupKey = "origin:a",
                    reason = "SINGLE_ORIGIN",
                    availableQuantity = (int?)null
                }
            }
        });
        var conflictResult = await conflictClient.PrepareBatchAsync(req, CancellationToken.None);
        Assert.False(conflictResult.IsSuccess);
        Assert.Equal(ResultStatus.Conflict, conflictResult.Status);
        Assert.Equal(CartErrorCodes.RouteChanged, conflictResult.ErrorCode);
        var failure = Assert.IsAssignableFrom<ICartFactsBatchFailure>(conflictResult);
        Assert.Equal(batchId, failure.Error.BatchId);
        Assert.Single(failure.Error.Lines);

        var (notFoundClient, _) = CreateClient(HttpStatusCode.NotFound, new
        {
            code = "BATCH_NOT_FOUND",
            error = "یافت نشد",
            batchId,
            lines = Array.Empty<object>()
        });
        var notFoundResult = await notFoundClient.PrepareBatchAsync(req, CancellationToken.None);
        Assert.Equal(ResultStatus.NotFound, notFoundResult.Status);
        Assert.Equal("BATCH_NOT_FOUND", notFoundResult.ErrorCode);

        var (unavailableClient, _) = CreateClient(HttpStatusCode.ServiceUnavailable, new
        {
            code = "BATCH_UNAVAILABLE",
            error = "در دسترس نیست",
            batchId,
            lines = Array.Empty<object>()
        });
        var unavailableResult = await unavailableClient.PrepareBatchAsync(req, CancellationToken.None);
        Assert.Equal(ResultStatus.Failure, unavailableResult.Status);
        Assert.Equal("BATCH_UNAVAILABLE", unavailableResult.ErrorCode);

        var (authClient, _) = CreateClient(HttpStatusCode.Unauthorized, new { error = "unauthorized" });
        var authResult = await authClient.PrepareBatchAsync(req, CancellationToken.None);
        Assert.Equal(CartErrorCodes.ServiceUnauthorized, authResult.ErrorCode);

        var (timeoutClient, _) = CreateThrowingClient(new HttpRequestException("down"));
        var timeoutResult = await timeoutClient.PrepareBatchAsync(req, CancellationToken.None);
        Assert.Equal(CartErrorCodes.BatchUnavailable, timeoutResult.ErrorCode);
    }

    [Fact]
    public async Task PreviewAsync_MismatchedLineNetAmount_ReturnsInvalid()
    {
        var payload = new
        {
            contractVersion = "facts-v1",
            route = "Cart",
            couponCode = (string?)null,
            addressVersion = (string?)null,
            addressSnapshot = (object?)null,
            destinationCityCode = (string?)null,
            groups = new object[]
            {
                new
                {
                    groupKey = "digital",
                    reservationId = (Guid?)null,
                    shippingOriginId = (string?)null,
                    shippingOriginLabel = (string?)null,
                    items = new object[]
                    {
                        new
                        {
                            type = "course",
                            externalId = "course-1",
                            parentExternalId = (string?)null,
                            title = "دوره",
                            quantity = 1,
                            basePriceInNoor = 100,
                            itemDiscountInNoor = 10,
                            couponDiscountInNoor = 5,
                            netAmountInNoor = 90,
                            parcel = (object?)null
                        }
                    },
                    totals = new
                    {
                        originalTotalInNoor = 100,
                        itemDiscountInNoor = 10,
                        couponDiscountInNoor = 5,
                        goodsSubtotalAfterItemDiscountInNoor = 90,
                        netTotalInNoor = 85
                    }
                }
            },
            totals = new
            {
                originalTotalInNoor = 100,
                itemDiscountInNoor = 10,
                couponDiscountInNoor = 5,
                goodsSubtotalAfterItemDiscountInNoor = 90,
                netTotalInNoor = 85
            }
        };

        var (client, _) = CreateClient(HttpStatusCode.OK, payload);
        var result = await client.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [CourseItem]),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, result.ErrorCode);
    }

    [Fact]
    public async Task Client_InvalidRequests_RejectBeforeHttpCall()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK, new { });

        var dupResult = await client.PrepareSingleAsync(
            new CartFactsPrepareRequest(Guid.NewGuid(), "user-1", [CourseItem, CourseItem]),
            CancellationToken.None);
        Assert.False(dupResult.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, dupResult.ErrorCode);

        var numericProductResult = await client.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput("12345", ProductItemType.Product, 1)]),
            CancellationToken.None);
        Assert.False(numericProductResult.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, numericProductResult.ErrorCode);

        var longIdResult = await client.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [new CartItemInput(new string('a', 101), ProductItemType.Course, 1)]),
            CancellationToken.None);
        Assert.False(longIdResult.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, longIdResult.ErrorCode);

        var localExpiryResult = await client.PrepareSingleAsync(
            new CartFactsPrepareRequest(
                Guid.NewGuid(),
                "user-1",
                [CourseItem],
                ExpiresAtUtc: new DateTime(2026, 12, 27, 15, 0, 0, DateTimeKind.Local)),
            CancellationToken.None);
        Assert.False(localExpiryResult.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, localExpiryResult.ErrorCode);

        Assert.Null(handler.LastPath);
    }
}
