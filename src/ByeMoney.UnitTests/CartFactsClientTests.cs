using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;

namespace ByeMoney.UnitTests;

public sealed class CartFactsClientTests
{
    private static readonly CartItemInput CourseItem = new("course-1", ProductItemType.Course, 1);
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

    private static object ValidParcelJson(int weightGrams = 500) => new
    {
        weightGrams,
        lengthCm = 20,
        widthCm = 15,
        heightCm = 10,
        isFragile = false,
        boxTypeId = 4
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
            new CartFactsPreviewRequest("user-1", [CourseItem, ProductA, ProductB], "SAVE10"),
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
    public async Task PrepareSingleAsync_ValidMixedCart_MapsResponseAndUtcExpiration()
    {
        var cartId = Guid.NewGuid();
        var payload = new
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
            destinationCityCode = "1024",
            shippingOriginId = "tabriz",
            shippingOriginLabel = "انبار تبریز",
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
            new CartFactsPrepareRequest(cartId, "user-1", [CourseItem, ProductA]),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal("/api/integrations/byemoney/v1/carts/facts/prepare", handler.LastPath);
        Assert.Equal(DateTimeKind.Utc, result.Value.ExpiresAtUtc.Kind);
        Assert.Equal("tabriz", result.Value.ShippingOriginId);
        Assert.Equal("1024", result.Value.DestinationCityCode);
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
                            quantity = 1,
                            basePriceInNoor = 100,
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
    public async Task PrepareBatchAsync_ConflictRouteChanged_PreservesBatchErrorDetails()
    {
        var batchId = Guid.NewGuid();
        var errorPayload = new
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
        };

        var (client, _) = CreateClient(HttpStatusCode.Conflict, errorPayload);
        var result = await client.PrepareBatchAsync(
            new BatchCartFactsPrepareRequest(
                batchId,
                "user-1",
                [ProductA, ProductB],
                null,
                new DateTime(2026, 12, 27, 16, 30, 0, DateTimeKind.Utc)),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(CartErrorCodes.RouteChanged, result.ErrorCode);
        var failure = Assert.IsAssignableFrom<ICartFactsBatchFailure>(result);
        Assert.Equal(batchId, failure.Error.BatchId);
        Assert.Single(failure.Error.Lines);
        Assert.Equal("prod-a", failure.Error.Lines[0].ExternalId);
    }

    [Fact]
    public async Task PreviewAsync_PhysicalMissingDestinationCityCode_ReturnsInvalid()
    {
        var payload = new
        {
            contractVersion = "facts-v1",
            route = "Cart",
            couponCode = (string?)null,
            addressVersion = "v1",
            addressSnapshot = ValidAddressJson(),
            destinationCityCode = (string?)null,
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
        var result = await client.PreviewAsync(
            new CartFactsPreviewRequest("user-1", [ProductA]),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, result.ErrorCode);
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
    public async Task PrepareSingleAsync_DuplicateRequestItems_RejectsBeforeHttpCall()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK, new { });
        var result = await client.PrepareSingleAsync(
            new CartFactsPrepareRequest(Guid.NewGuid(), "user-1", [CourseItem, CourseItem]),
            CancellationToken.None);

        Assert.False(result.IsSuccess);
        Assert.Equal(CartErrorCodes.Invalid, result.ErrorCode);
        Assert.Null(handler.LastPath);
    }
}
