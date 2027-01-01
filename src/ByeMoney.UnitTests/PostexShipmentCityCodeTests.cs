using System.Net;
using System.Text;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Delivery.Interfaces;
using ByeMoney.Application.Resources;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Infrastructure.Modules.PostexIntegration;
using ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;
using FluentAssertions;
using Microsoft.Extensions.Logging;

namespace ByeMoney.UnitTests;

public sealed class PostexShipmentCityCodeTests
{
    [Fact]
    public async Task CreatesParcelWithCarrierCodeAndDoesNotListPostexCities()
    {
        var http = new RecordingHandler();
        var reader = new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) };
        var client = Client(http, reader);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        reader.CityDocumentId.Should().Be("city-mashhad");
        reader.Province.Should().Be("خراسان رضوی");
        reader.City.Should().Be("مشهد");
        http.Paths.Should().NotContain(path => path.Contains("locality/cities", StringComparison.Ordinal));
        http.Paths.Should().Contain(path => path.Contains("parcels/bulk", StringComparison.Ordinal));
        http.LastPostBody.Should().Contain("\"city_id\":301");
    }

    [Fact]
    public async Task LegacyOrderLooksUpExactStoredNames()
    {
        var http = new RecordingHandler();
        var reader = new FakeCityCodeReader { Result = DeliveryCityCodeRead.NotFound() };
        var client = Client(http, reader);

        var result = await client.CreateOrGetParcelAsync(Request(cityDocumentId: null), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentCityNotFound);
        reader.CityDocumentId.Should().BeNull();
        reader.Province.Should().Be("خراسان رضوی");
        reader.City.Should().Be("مشهد");
        http.Paths.Should().NotContain(path => path.Contains("parcels/bulk", StringComparison.Ordinal));
        http.Paths.Should().NotContain(path => path.Contains("locality/cities", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ExistingParcelSkipsCityLookup()
    {
        var http = new RecordingHandler { ExistingParcel = true };
        var reader = new FakeCityCodeReader();
        var client = Client(http, reader);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.AlreadyExists);
        result.ProviderParcelId.Should().Be("99");
        reader.Calls.Should().Be(0);
        http.Paths.Should().NotContain(path => path.Contains("parcels/bulk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReadsActualCarrierCostFromNonDuplicatedIrrShippingRates()
    {
        var http = new RecordingHandler
        {
            ExistingParcel = true,
            ExistingBody = """
            {
              "parcel_no": 3621946461894,
              "current_status": { "code": 11112, "name": "REGISTREDED" },
              "shipment": [
                {
                  "is_duplicated": true,
                  "shipping_rate": { "currency": "IRR", "total_amount": 999999 }
                },
                {
                  "is_duplicated": false,
                  "tracking": { "tracking_number": "210160528202604564694147" },
                  "shipping_rate": {
                    "currency": "IRR",
                    "discount": 0,
                    "vat": 255550,
                    "amount": 2555500,
                    "vas_amount": 0,
                    "total_amount": 2811050
                  }
                }
              ]
            }
            """
        };
        var client = Client(http, new FakeCityCodeReader());

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.AlreadyExists);
        result.ActualCarrierCostIrr.Should().Be(2_811_050m);
        result.ActualCarrierCostCurrency.Should().Be("IRR");
    }

    [Fact]
    public async Task SumsMultipleNonDuplicatedIrrShipmentRates()
    {
        var http = new RecordingHandler
        {
            ExistingParcel = true,
            ExistingBody = """
            {
              "parcel_no": 42,
              "shipment": [
                { "is_duplicated": false, "shipping_rate": { "currency": "IRR", "total_amount": 1000000 } },
                { "is_duplicated": false, "shipping_rate": { "currency": "IRR", "total_amount": 250000 } }
              ]
            }
            """
        };
        var client = Client(http, new FakeCityCodeReader());

        var result = await client.GetParcelAsync("BM-1", CancellationToken.None);

        result.ActualCarrierCostIrr.Should().Be(1_250_000m);
        result.ActualCarrierCostCurrency.Should().Be("IRR");
    }

    [Fact]
    public async Task PreservesZeroActualCarrierCostWhenCurrencyIsIrr()
    {
        var http = new RecordingHandler
        {
            ExistingParcel = true,
            ExistingBody = """
            {
              "parcel_no": 43,
              "shipment": [
                { "is_duplicated": false, "shipping_rate": { "currency": "IRR", "total_amount": 0 } }
              ]
            }
            """
        };
        var client = Client(http, new FakeCityCodeReader());

        var result = await client.GetParcelAsync("BM-1", CancellationToken.None);

        result.ActualCarrierCostIrr.Should().Be(0m);
        result.ActualCarrierCostCurrency.Should().Be("IRR");
    }

    [Theory]
    [InlineData("""{"parcel_no":99,"parent":{"code":1},"status_code":10000,"shipment":[{"is_duplicated":false,"shipping_rate":{"currency":"IRR","total_amount":2811050}}]}""")]
    [InlineData("""{"parcel_no":99,"shipment":[{"is_duplicated":false,"shipping_rate":{"currency":"USD","total_amount":10}}]}""")]
    [InlineData("""{"parcel_no":99,"shipment":[{"is_duplicated":false,"shipping_rate":{"currency":"IRR","total_amount":-5}}]}""")]
    [InlineData("""{"parcel_no":99,"shipment":[{"is_duplicated":true,"shipping_rate":{"currency":"IRR","total_amount":2811050}}]}""")]
    public async Task LeavesActualCarrierCostNullForPendingOrInvalidRates(string body)
    {
        var http = new RecordingHandler { ExistingParcel = true, ExistingBody = body };
        var client = Client(http, new FakeCityCodeReader());

        var result = await client.GetParcelAsync("BM-1", CancellationToken.None);

        result.ActualCarrierCostIrr.Should().BeNull();
        result.ActualCarrierCostCurrency.Should().BeNull();
    }

    [Fact]
    public async Task ReadFailureDoesNotCreateAnotherParcel()
    {
        var http = new RecordingHandler { ReadStatus = HttpStatusCode.InternalServerError };
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentReadFailed);
        http.Paths.Should().NotContain(path => path.Contains("parcels/bulk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SuccessWithoutParcelNumberDoesNotCreateAnotherParcel()
    {
        var http = new RecordingHandler { ExistingParcel = true, ExistingBody = """{"status_name":"IN_TRANSIT"}""" };
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentReadFailed);
        http.Paths.Should().NotContain(path => path.Contains("parcels/bulk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UnpaidExistingParcelIsPendingAndSkipsCreate()
    {
        var http = new RecordingHandler
        {
            ExistingParcel = true,
            ExistingBody = """{"parcel_no":99,"parent":{"code":1,"name":"PAYMENT_PENDING"},"status_code":10000,"tracking_number":"**********"}"""
        };
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.PendingPayment);
        result.ProviderParcelId.Should().Be("99");
        result.TrackingCode.Should().BeNull();
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentPaymentPending);
        http.Paths.Should().NotContain(path => path.Contains("parcels/bulk", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PaymentRequiredResponseStaysPendingAfterReread()
    {
        var http = new RecordingHandler { PaymentRequired = true };
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.PendingPayment);
        result.ProviderParcelId.Should().Be("1319906676294");
        http.Paths.Count(path => path.Contains("parcels/bulk", StringComparison.Ordinal)).Should().Be(1);
    }

    [Fact]
    public async Task IncompleteParcelIsRejectedBeforeReadOrBulk()
    {
        var http = new RecordingHandler();
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });
        var request = Request("city-mashhad") with
        {
            Parcel = SampleDetails() with { TotalWeightGrams = 0 }
        };

        var result = await client.CreateOrGetParcelAsync(request, CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentParcelRequired);
        http.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task BulkBodyCarriesFrozenParcelFactsAndBoxType()
    {
        var http = new RecordingHandler();
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        using var body = JsonDocument.Parse(http.LastPostBody!);
        var parcel = body.RootElement.GetProperty("parcels").EnumerateArray().Single();
        var properties = parcel.GetProperty("parcel_properties");
        properties.GetProperty("box_type_id").GetInt32().Should().Be(5);
        properties.GetProperty("length").GetInt32().Should().Be(15);
        properties.GetProperty("width").GetInt32().Should().Be(10);
        properties.GetProperty("height").GetInt32().Should().Be(20);
        properties.GetProperty("total_weight").GetInt32().Should().Be(750);
        properties.GetProperty("total_value").GetInt64().Should().Be(60_000_000);
        properties.GetProperty("is_fragile").GetBoolean().Should().BeTrue();

        var item = parcel.GetProperty("parcel_items").EnumerateArray().Single();
        item.GetProperty("description").GetString().Should().Be("شمش");
        item.GetProperty("quantity").GetInt32().Should().Be(1);
        item.GetProperty("weight").GetInt32().Should().Be(750);
        item.GetProperty("price").GetInt64().Should().Be(60_000_000);

        parcel.GetProperty("courier").GetProperty("name").GetString().Should().Be("IR_POST");
        parcel.GetProperty("courier").GetProperty("service_type").GetString().Should().Be("EXPRESS");
        parcel.GetProperty("courier").GetProperty("payment_type").GetString().Should().Be("SENDER");
        var added = parcel.GetProperty("added_service");
        added.GetProperty("request_label").GetBoolean().Should().BeFalse();
        added.GetProperty("request_packaging").GetBoolean().Should().BeFalse();
        added.GetProperty("request_sms_notification").GetBoolean().Should().BeFalse();
        parcel.GetProperty("from").GetProperty("location").GetProperty("lat").GetDouble().Should().Be(36.92);
        parcel.GetProperty("from").GetProperty("location").GetProperty("lon").GetDouble().Should().Be(50.65);
        body.RootElement.GetProperty("collection_type").GetString().Should().Be("pick_up");
        parcel.GetProperty("ready_to_accept").GetBoolean().Should().BeTrue();
        parcel.GetProperty("custom_order_no").GetString().Should().Be("BM-1");
    }

    [Theory]
    [InlineData(null, null, "IR_POST", "EXPRESS")]
    [InlineData(" ", "bad service", "IR_POST", "EXPRESS")]
    [InlineData("chapar", "priority", "CHAPAR", "PRIORITY")]
    public async Task BulkBodyUsesRequestCourierAndExplicitAddedService(
        string? courier, string? service, string expectedCourier, string expectedService)
    {
        var http = new RecordingHandler();
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        await client.CreateOrGetParcelAsync(
            Request("city-mashhad") with { CourierCode = courier, ServiceType = service },
            CancellationToken.None);

        using var body = JsonDocument.Parse(http.LastPostBody!);
        var parcel = body.RootElement.GetProperty("parcels").EnumerateArray().Single();
        parcel.GetProperty("courier").GetProperty("name").GetString().Should().Be(expectedCourier);
        parcel.GetProperty("courier").GetProperty("service_type").GetString().Should().Be(expectedService);
        parcel.GetProperty("added_service").GetProperty("request_label").GetBoolean().Should().BeFalse();
        parcel.GetProperty("added_service").GetProperty("request_packaging").GetBoolean().Should().BeFalse();
        parcel.GetProperty("added_service").GetProperty("request_sms_notification").GetBoolean().Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BulkBodySendsRequestPackagingFromRequestAndKeepsLabelAndSmsFalse(bool requestPackaging)
    {
        var http = new RecordingHandler();
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        await client.CreateOrGetParcelAsync(
            Request("city-mashhad") with { RequestPackaging = requestPackaging },
            CancellationToken.None);

        using var body = JsonDocument.Parse(http.LastPostBody!);
        var added = body.RootElement.GetProperty("parcels").EnumerateArray().Single().GetProperty("added_service");
        added.GetProperty("request_label").GetBoolean().Should().BeFalse();
        added.GetProperty("request_packaging").GetBoolean().Should().Be(requestPackaging);
        added.GetProperty("request_sms_notification").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task BulkBodyListsEveryCartItemAndUsesAggregatedProperties()
    {
        var http = new RecordingHandler();
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });
        var request = Request("city-mashhad") with
        {
            Parcel = new ShipmentParcelDetails(
                "BM-cart",
                [
                    new ShipmentParcelItem("شمش", 1, 500, 40_000_000),
                    new ShipmentParcelItem("سکه", 2, 250, 10_000_000)
                ],
                BoxTypeId: 6,
                LengthCm: 20,
                WidthCm: 15,
                HeightCm: 20,
                TotalWeightGrams: 1250,
                TotalValueIrr: 50_000_000,
                IsFragile: true)
        };

        await client.CreateOrGetParcelAsync(request, CancellationToken.None);

        using var body = JsonDocument.Parse(http.LastPostBody!);
        var parcel = body.RootElement.GetProperty("parcels").EnumerateArray().Single();
        parcel.GetProperty("custom_order_no").GetString().Should().Be("BM-cart");
        var properties = parcel.GetProperty("parcel_properties");
        properties.GetProperty("box_type_id").GetInt32().Should().Be(6);
        properties.GetProperty("length").GetInt32().Should().Be(20);
        properties.GetProperty("width").GetInt32().Should().Be(15);
        properties.GetProperty("height").GetInt32().Should().Be(20);
        properties.GetProperty("total_weight").GetInt32().Should().Be(1250);
        properties.GetProperty("total_value").GetInt64().Should().Be(50_000_000);
        properties.GetProperty("is_fragile").GetBoolean().Should().BeTrue();

        var items = parcel.GetProperty("parcel_items").EnumerateArray().ToArray();
        items.Should().HaveCount(2);
        items[0].GetProperty("description").GetString().Should().Be("شمش");
        items[0].GetProperty("quantity").GetInt32().Should().Be(1);
        items[0].GetProperty("weight").GetInt32().Should().Be(500);
        items[0].GetProperty("price").GetInt64().Should().Be(40_000_000);
        items[1].GetProperty("description").GetString().Should().Be("سکه");
        items[1].GetProperty("quantity").GetInt32().Should().Be(2);
        items[1].GetProperty("weight").GetInt32().Should().Be(250);
        items[1].GetProperty("price").GetInt64().Should().Be(10_000_000);
    }

    [Fact]
    public async Task PickUpWithoutOriginCoordinatesStopsBeforeBulk()
    {
        var http = new RecordingHandler();
        var reader = new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) };
        var client = Client(
            http,
            reader,
            lat: null,
            lon: null);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentOriginCoordinatesRequired);
        reader.Calls.Should().Be(0);
        http.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task DropOffDoesNotNeedCoordinatesAndKeepsCollectionType()
    {
        var http = new RecordingHandler();
        var client = Client(
            http,
            new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) },
            lat: null,
            lon: null);

        await client.CreateOrGetParcelAsync(
            Request("city-mashhad", "courier_drop_off"), CancellationToken.None);

        using var body = JsonDocument.Parse(http.LastPostBody!);
        body.RootElement.GetProperty("collection_type").GetString().Should().Be("courier_drop_off");
        var parcel = body.RootElement.GetProperty("parcels").EnumerateArray().Single();
        parcel.GetProperty("ready_to_accept").GetBoolean().Should().BeFalse();
        var location = parcel.GetProperty("from").GetProperty("location");
        location.TryGetProperty("lat", out _).Should().BeFalse();
        location.TryGetProperty("lon", out _).Should().BeFalse();
    }

    [Fact]
    public async Task OfficeDropOffOmitsCoordinates()
    {
        var http = new RecordingHandler();
        var client = Client(
            http,
            new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) },
            lat: null,
            lon: null);

        await client.CreateOrGetParcelAsync(
            Request("city-mashhad", "postex_drop_off"), CancellationToken.None);

        using var body = JsonDocument.Parse(http.LastPostBody!);
        body.RootElement.GetProperty("collection_type").GetString().Should().Be("postex_drop_off");
        var location = body.RootElement.GetProperty("parcels").EnumerateArray().Single()
            .GetProperty("from").GetProperty("location");
        location.TryGetProperty("lat", out _).Should().BeFalse();
        location.TryGetProperty("lon", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("courier_drop_off")]
    [InlineData("postex_drop_off")]
    public async Task DropOffRejectedForMissingOfficeReturnsDomainMessage(string collectionType)
    {
        const string body = """{"invalid_fields":{"drop_off_location_id":["required"]},"message":"خطا"}""";
        var http = new RecordingHandler { BulkStatus = HttpStatusCode.BadRequest, BulkBody = body };
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) }, lat: null, lon: null);

        var result = await client.CreateOrGetParcelAsync(
            Request("city-mashhad", collectionType), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentDropOffOfficeRequired);
    }

    [Fact]
    public async Task ValidationErrorsAndInvalidFieldsAreIncludedInMessage()
    {
        const string modelErrors = """{"title":"One or more validation errors occurred.","status":400,"errors":{"Parcels[0].To.Contact.TelephoneNo":["The TelephoneNo field is required."]},"traceId":"0af"}""";
        var http = new RecordingHandler { BulkBody = modelErrors };
        var client = Client(http, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Contain("Parcels[0].To.Contact.TelephoneNo")
            .And.Contain("The TelephoneNo field is required.");

        const string businessErrors = """{"invalid_fields":{"courier":["The Courier field is required."]},"isSuccess":false,"message":"خطا در داده های ورودی"}""";
        var businessHttp = new RecordingHandler { BulkBody = businessErrors };
        var businessClient = Client(businessHttp, new FakeCityCodeReader { Result = DeliveryCityCodeRead.Found(301) });

        var businessResult = await businessClient.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        businessResult.ErrorMessage.Should().Contain("courier: The Courier field is required.")
            .And.Contain("خطا در داده های ورودی");
    }

    [Fact]
    public async Task EmptyOriginsAreRejectedBeforeHttp()
    {
        var http = new RecordingHandler();
        var options = new PostexOptions
        {
            Enabled = true,
            ApiKey = "test-key",
            Origins = new Dictionary<string, PostexSenderOptions>(StringComparer.OrdinalIgnoreCase)
        };
        var client = new PostexShipmentClient(
            new HttpClient(http) { BaseAddress = new Uri("https://postex.test/") },
            options,
            new FakeCityCodeReader());

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentOriginNotConfigured);
        http.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task SampleProfileWithDropOffIsRejectedBeforeHttp()
    {
        var http = new RecordingHandler();
        var client = ClientWithSender(http, new PostexSenderOptions
        {
            Lat = 36.92,
            Lon = 50.65,
            CompanyName = "خاک تا افلاک"
        });

        var result = await client.CreateOrGetParcelAsync(
            Request("city-mashhad", "courier_drop_off"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentOriginSampleProfile);
        http.Paths.Should().BeEmpty();
    }

    [Fact]
    public async Task SampleProfileWithCoordinatesUsesSampleMessageNotMissingCoordinates()
    {
        var http = new RecordingHandler();
        var client = ClientWithSender(http, new PostexSenderOptions { Lat = 36.92, Lon = 50.65 });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentOriginSampleProfile);
        result.ErrorMessage.Should().NotBe(OrderErrors.ShipmentOriginCoordinatesRequired);
        http.Paths.Should().BeEmpty();
    }

    [Theory]
    [InlineData("""{"result":[{"is_success":false,"message":"کد پستی نامعتبر است"}]}""", "کد پستی نامعتبر است")]
    [InlineData("""{"Result":[{"IsSuccess":false,"Message":"اعتبار کافی نیست"}]}""", "اعتبار کافی نیست")]
    [InlineData("""{"is_success":false,"message":"درخواست رد شد"}""", "درخواست رد شد")]
    public async Task BulkHttp200FailureVariantsReturnFailedWithCarrierMessage(string bulkBody, string expectedMessage)
    {
        var http = new RecordingHandler
        {
            BulkStatus = HttpStatusCode.OK,
            BulkBody = bulkBody
        };
        var client = Client(http, new FakeCityCodeReader { Result = new(DeliveryCityCodeStatus.Found, 259) });

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Failed);
        result.ErrorMessage.Should().Contain(expectedMessage);
    }

    [Fact]
    public async Task BulkHttp200WithUnknownShapeAndNotFoundLogsSafeSummary()
    {
        var http = new RecordingHandler
        {
            BulkStatus = HttpStatusCode.OK,
            BulkBody = """{"data":[],"message":"وضعیت نامشخص","mobile_no":"09123456789"}"""
        };
        var logger = new CapturingLogger<PostexShipmentClient>();
        var options = new PostexOptions
        {
            Enabled = true,
            ApiKey = "test-key",
            ReadyToAccept = false,
            Origins = new Dictionary<string, PostexSenderOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["ramsar"] = WarehouseSender(36.92, 50.65)
            }
        };
        var client = new PostexShipmentClient(
            new HttpClient(http) { BaseAddress = new Uri("https://postex.test/") },
            options,
            new FakeCityCodeReader { Result = new(DeliveryCityCodeStatus.Found, 259) },
            logger);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Uncertain);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentReferenceMissing);
        logger.Warnings.Should().ContainSingle();
        logger.Warnings[0].Should().Contain("BM-1");
        logger.Warnings[0].Should().Contain("keys=[data,message,mobile_no]");
        logger.Warnings[0].Should().Contain("وضعیت نامشخص");
        logger.Warnings[0].Should().NotContain("09123456789");
    }

    [Fact]
    public async Task BulkHttp200ResultDataWithParcelNoRecoversWhenCustomOrderNoReturnsNotFound()
    {
        var http = new RecordingHandler
        {
            BulkStatus = HttpStatusCode.OK,
            BulkBody = """{"order_no":55001,"pick_up_price":0,"shipping_price":120000,"total_price":120000,"result":[{"isSuccess":true,"data":{"parcel_no":9988776655,"custom_order_no":"BM-1","status_code":10000,"tracking_number":"**********"}}]}"""
        };
        var logger = new CapturingLogger<PostexShipmentClient>();
        var client = ClientWithLogger(http, logger);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.PendingPayment);
        result.ProviderParcelId.Should().Be("9988776655");
        result.TrackingCode.Should().BeNull();
        logger.Infos.Should().ContainSingle();
        logger.Infos[0].Should().Contain("9988776655");
        logger.Infos[0].Should().Contain("orderNo=55001");
        logger.Warnings.Should().BeEmpty();
    }

    [Fact]
    public async Task BulkHttp200ResultDataWithNestedParcelRecoversWhenCustomOrderNoReturnsNotFound()
    {
        var http = new RecordingHandler
        {
            BulkStatus = HttpStatusCode.OK,
            BulkBody = """{"order_no":55002,"result":[{"isSuccess":true,"data":{"custom_order_no":"BM-1","parcel":{"parcelNo":"1122334455","tracking_number":"12345678901234567890"}}}]}"""
        };
        var logger = new CapturingLogger<PostexShipmentClient>();
        var client = ClientWithLogger(http, logger);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Created);
        result.ProviderParcelId.Should().Be("1122334455");
        result.TrackingCode.Should().Be("12345678901234567890");
    }

    [Fact]
    public async Task BulkHttp200ResultDataWithoutParcelNoLogsSafeDataKeysAndReturnsUncertain()
    {
        var http = new RecordingHandler
        {
            BulkStatus = HttpStatusCode.OK,
            BulkBody = """{"order_no":55003,"result":[{"isSuccess":true,"data":{"status":"pending","mobile_no":"09123456789"}}]}"""
        };
        var logger = new CapturingLogger<PostexShipmentClient>();
        var client = ClientWithLogger(http, logger);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Uncertain);
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentReferenceMissing);
        logger.Warnings.Should().ContainSingle();
        logger.Warnings[0].Should().Contain("orderNo=55003");
        logger.Warnings[0].Should().Contain("dataType=Object");
        logger.Warnings[0].Should().Contain("dataKeys=[status,mobile_no]");
        logger.Warnings[0].Should().NotContain("09123456789");
    }

    [Theory]
    [InlineData("""{"order_no":55004,"result":[{"isSuccess":true,"data":{"parcel_no":1022041433569,"custom_order_no":"BM-OTHER"}}]}""", "customOrderNo=BM-OTHER")]
    [InlineData("""{"order_no":55005,"result":[{"isSuccess":true,"data":{"parcel_no":1022041433569}}]}""", "parcelNo=1022041433569")]
    [InlineData("""{"order_no":55006,"result":[{"isSuccess":true,"data":{"parcel_no":1022041433569,"custom_order_no":null}}]}""", "customOrderNo=null")]
    [InlineData("""{"order_no":55007,"result":[{"isSuccess":true,"data":{"parcel_no":1022041433569,"custom_order_no":"   "}}]}""", "customOrderNo=empty")]
    [InlineData("""{"order_no":55008,"result":[{"isSuccess":true,"data":{"custom_order_no":"BM-OTHER","parcel":{"parcelNo":"1022041433569","custom_order_no":"BM-1"}}}]}""", "customOrderNo=BM-OTHER")]
    public async Task BulkHttp200ResultDataWithMismatchedOrMissingCustomOrderNoIsRejected(
        string bulkBody,
        string expectedLogToken)
    {
        var http = new RecordingHandler
        {
            BulkStatus = HttpStatusCode.OK,
            BulkBody = bulkBody
        };
        var logger = new CapturingLogger<PostexShipmentClient>();
        var client = ClientWithLogger(http, logger);

        var result = await client.CreateOrGetParcelAsync(Request("city-mashhad"), CancellationToken.None);

        result.Outcome.Should().Be(ShipmentCreateOutcome.Uncertain);
        result.ProviderParcelId.Should().BeNull();
        result.ErrorMessage.Should().Be(OrderErrors.ShipmentReferenceMissing);
        logger.Infos.Should().BeEmpty();
        logger.Warnings.Should().ContainSingle();
        logger.Warnings[0].Should().Contain("BM-1");
        logger.Warnings[0].Should().Contain(expectedLogToken);
    }

    private static PostexShipmentClient ClientWithLogger(
        RecordingHandler http,
        CapturingLogger<PostexShipmentClient> logger)
    {
        var options = new PostexOptions
        {
            Enabled = true,
            ApiKey = "test-key",
            ReadyToAccept = false,
            Origins = new Dictionary<string, PostexSenderOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["ramsar"] = WarehouseSender(36.92, 50.65)
            }
        };
        return new PostexShipmentClient(
            new HttpClient(http) { BaseAddress = new Uri("https://postex.test/") },
            options,
            new FakeCityCodeReader { Result = new(DeliveryCityCodeStatus.Found, 259) },
            logger);
    }

    private sealed class CapturingLogger<T> : ILogger<T>
    {
        public List<string> Warnings { get; } = [];
        public List<string> Infos { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
            {
                Warnings.Add(formatter(state, exception));
            }
            else if (logLevel == LogLevel.Information)
            {
                Infos.Add(formatter(state, exception));
            }
        }
    }

    private static PostexShipmentClient Client(
        RecordingHandler http,
        FakeCityCodeReader reader,
        double? lat = 36.92,
        double? lon = 50.65) =>
        ClientWithSender(http, WarehouseSender(lat, lon), reader);

    private static PostexSenderOptions WarehouseSender(double? lat, double? lon) => new()
    {
        FirstName = "خاک",
        LastName = "تا افلاک",
        CompanyName = "خاک تا افلاک",
        MobileNo = "09115520000",
        TelephoneNo = "01155220000",
        Address = "رامسر، خیابان ساحلی، پلاک ۱۲",
        CityId = 573,
        CityName = "رامسر",
        Lat = lat,
        Lon = lon
    };

    private static PostexShipmentClient ClientWithSender(
        RecordingHandler http,
        PostexSenderOptions sender,
        FakeCityCodeReader? reader = null)
    {
        var options = new PostexOptions
        {
            Enabled = true,
            ApiKey = "test-key",
            ReadyToAccept = false,
            Origins = new Dictionary<string, PostexSenderOptions>(StringComparer.OrdinalIgnoreCase)
            {
                ["ramsar"] = sender
            }
        };
        return new PostexShipmentClient(
            new HttpClient(http) { BaseAddress = new Uri("https://postex.test/") },
            options,
            reader ?? new FakeCityCodeReader());
    }

    private static ShipmentCreateRequest Request(string? cityDocumentId, string? collectionType = "pick_up") =>
        new(
            new ShipmentParty(
                "علی محمدی", "09121111111", null, null, null,
                "خیابان نمونه", "مشهد", "خراسان رضوی", "1234567890", cityDocumentId),
            SampleDetails(),
            OriginId: "ramsar",
            CollectionType: collectionType);

    private static ShipmentParcelDetails SampleDetails() =>
        new(
            "BM-1",
            [new ShipmentParcelItem("شمش", 1, 750, 60_000_000)],
            BoxTypeId: 5,
            LengthCm: 15,
            WidthCm: 10,
            HeightCm: 20,
            TotalWeightGrams: 750,
            TotalValueIrr: 60_000_000,
            IsFragile: true);

    private sealed class FakeCityCodeReader : IDeliveryCityCodeReader
    {
        public int Calls { get; private set; }

        public string? CityDocumentId { get; private set; }

        public string? Province { get; private set; }

        public string? City { get; private set; }

        public DeliveryCityCodeRead Result { get; init; } = DeliveryCityCodeRead.NotFound();

        public Task<DeliveryCityCodeRead> ReadAsync(
            string? cityDocumentId, string province, string city, CancellationToken ct)
        {
            Calls++;
            CityDocumentId = cityDocumentId;
            Province = province;
            City = city;
            return Task.FromResult(Result);
        }
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        public string? LastPostBody { get; private set; }

        public bool ExistingParcel { get; init; }

        public string? ExistingBody { get; init; }

        public HttpStatusCode? ReadStatus { get; init; }

        public HttpStatusCode BulkStatus { get; init; } = HttpStatusCode.BadRequest;

        public string? BulkBody { get; init; }

        public bool PaymentRequired { get; init; }

        private int _reads;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            Paths.Add(path);
            if (request.Content is not null)
            {
                LastPostBody = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            if (path.Contains("custom-order-no", StringComparison.Ordinal))
            {
                var read = Interlocked.Increment(ref _reads);
                if (ReadStatus is HttpStatusCode status)
                {
                    return new HttpResponseMessage(status);
                }

                if (ExistingParcel)
                {
                    return Json(HttpStatusCode.OK, ExistingBody ?? """{"parcel_no":"99","tracking_number":"TRACK"}""");
                }

                if (PaymentRequired && read > 1)
                {
                    return Json(HttpStatusCode.OK,
                        """{"parcel_no":1319906676294,"parent":{"code":1},"status_code":10000,"tracking_number":"**********"}""");
                }

                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (PaymentRequired)
            {
                return Json(HttpStatusCode.PaymentRequired, """{"Message":"موجودی کافی نیست"}""");
            }

            return BulkBody is null
                ? new HttpResponseMessage(BulkStatus)
                : Json(BulkStatus, BulkBody);
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
