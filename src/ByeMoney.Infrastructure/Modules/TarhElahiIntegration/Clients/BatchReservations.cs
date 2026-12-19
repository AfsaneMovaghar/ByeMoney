using System.Net.Http.Json;
using System.Text.Json;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Modules.Purchases;

namespace ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;

public sealed class BatchReservations(HttpClient http) : IBatchReservations
{
    private const string Root = "api/integrations/byemoney/v1/cart-reservations/";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private sealed record CommitGroup(string GroupKey, Guid ReservationId, Guid CartId, Guid[] PurchaseIds);
    private sealed record Ack(Guid ReservationSetId, string State, Guid? QuoteVersion = null, DateTime? ExpiresAtUtc = null);

    private static BatchItem[] Items(CheckoutBatch b) => b.Selection.Select(i =>
        new BatchItem(CheckoutBatch.ItemTypeKey(i.Type), i.ExternalId, i.Quantity)).ToArray();

    public Task<BatchPreview> Preview(CheckoutBatch b, CancellationToken ct) =>
        Post<BatchPreview>("preview", (object)new { b.BuyerExternalUserId, items = Items(b), b.CouponCode }, ct);

    public Task<ReservedBatch> Prepare(CheckoutBatch b, CancellationToken ct) =>
        Post<ReservedBatch>("prepare", new { reservationSetId = b.Id, b.BuyerExternalUserId,
            items = Items(b), b.CouponCode, b.ExpiresAtUtc }, ct);

    public async Task Transition(CheckoutBatch b, string action, CancellationToken ct)
    {
        (string state, object body) = action switch
        {
            "check" => ("reserved", (object)new { b.BuyerExternalUserId, b.QuoteVersion }),
            "release" => ("released", (object)new { b.BuyerExternalUserId }),
            "commit" => ("committed", (object)new { b.BuyerExternalUserId, b.QuoteVersion,
                groups = b.Groups.Select(g => new CommitGroup(g.GroupKey, g.ReservationId, g.CartId, BatchView.Ids(g))) }),
            _ => throw new ArgumentException(nameof(action))
        };
        var ack = await Post<Ack>($"{b.Id:D}/{action}", body, ct);
        if (ack.ReservationSetId != b.Id || ack.State != state ||
            action == "check" && (ack.QuoteVersion != b.QuoteVersion || ack.ExpiresAtUtc != b.ExpiresAtUtc))
        {
            throw new JsonException();
        }
    }

    private async Task<T> Post<T>(string path, object body, CancellationToken ct)
    {
        using var response = await http.PostAsJsonAsync(Root + path, body, ct);
        if ((int)response.StatusCode is 400 or 404 or 409)
        {
            var error = await response.Content.ReadFromJsonAsync<BatchError>(cancellationToken: ct);
            if (error?.Code is "BATCH_INVALID" or "BATCH_CONFLICT" or "BATCH_NOT_FOUND" or CartErrorCodes.RouteChanged
                or "QUOTE_CHANGED" or "RESERVATION_EXPIRED" or "STOCK_UNAVAILABLE" or "ITEM_UNAVAILABLE"
                or "ORIGIN_INVALID" or "ADDRESS_CHANGED" or "COUPON_INVALID")
            {
                throw new ReservationException(error);
            }
        }
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new JsonException();
    }
}

