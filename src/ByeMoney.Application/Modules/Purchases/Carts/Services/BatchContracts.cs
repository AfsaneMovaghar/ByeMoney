using System.Text.Json.Serialization;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record BatchItem(string Type, string ExternalId, int Quantity)
{
    public static ProductItemType Parse(string type) => type switch
    {
        "course" => ProductItemType.Course,
        "product" => ProductItemType.Product,
        "course_chapter" => ProductItemType.CourseChapter,
        _ => throw new ArgumentException(nameof(type))
    };
}

public sealed record BatchLine(string Type, string ExternalId, string? ParentExternalId, int Quantity,
    string Title, decimal BasePriceInNoor, decimal ItemDiscountInNoor, decimal CouponDiscountInNoor, decimal PriceInNoor);
public sealed record BatchGroup(string GroupKey, string? ShippingOriginId, string? ShippingOriginLabel,
    string? ShippingRuleLabel, BatchLine[] Items, CheckoutBatchTotals Totals);
public sealed record BatchQuote(string? CouponCode, string? AddressVersion, BatchGroup[] Groups, CheckoutBatchTotals Totals);
public sealed record BatchPreview(string Route, BatchQuote Quote);
public sealed record LineFacts(string Type, string ExternalId, decimal? UnitSupplyCostAmount,
    string? UnitSupplyCostCurrency, ParcelFacts? Parcel);
public sealed record GroupFacts(string GroupKey, Guid ReservationId, int? ShippingOriginCityId,
    decimal? PackagingAmountInNoor, decimal? EstimatedCarrierCostIrr, bool RequestPostexPackaging, LineFacts[] Lines,
    CartShippingSnapshot? ShippingSnapshot = null);
public sealed record ReservationAddress(string Province, string City, string? PostalCode, string FullAddress,
    string RecipientName, string RecipientPhone, string CityDocumentId, string? Version = null)
{
    public ShippingAddress ToAddress(string version) =>
        new(Version ?? version, Province, City, PostalCode, FullAddress, RecipientName, RecipientPhone, CityDocumentId);
}

public sealed record ReservedBatch(Guid ReservationSetId, string BuyerExternalUserId, string State,
    Guid QuoteVersion, DateTime ExpiresAtUtc, BatchQuote Quote, ReservationAddress ShippingAddress, GroupFacts[] Details)
{
    public void Freeze(CheckoutBatch batch)
    {
        if (ReservationSetId != batch.Id || BuyerExternalUserId != batch.BuyerExternalUserId ||
            State != "reserved" || Quote.CouponCode != batch.CouponCode || Details.Length != Quote.Groups.Length ||
            ExpiresAtUtc > batch.ExpiresAtUtc || Quote.AddressVersion is null)
        {
            throw new ArgumentException(nameof(Quote));
        }
        var groups = Quote.Groups.OrderBy(x => x.GroupKey, StringComparer.Ordinal).Select(group =>
        {
            var facts = Details.Single(x => x.GroupKey == group.GroupKey);
            if (facts.Lines.Length != group.Items.Length)
            {
                throw new ArgumentException(nameof(Details));
            }
            var lines = group.Items.Select(line =>
            {
                var info = facts.Lines.Single(x => x.Type == line.Type && x.ExternalId == line.ExternalId);
                return new CartQuoteItem(line.ExternalId, line.Title, line.BasePriceInNoor, line.ItemDiscountInNoor,
                    line.CouponDiscountInNoor, line.PriceInNoor, BatchItem.Parse(line.Type), line.ParentExternalId,
                    line.Quantity, info.Parcel, info.UnitSupplyCostAmount, info.UnitSupplyCostCurrency);
            }).ToArray();
            return new CheckoutBatchGroupQuote(group.GroupKey, Guid.NewGuid(), facts.ReservationId,
                group.ShippingOriginId, group.ShippingOriginLabel, group.ShippingRuleLabel, facts.ShippingOriginCityId,
                facts.PackagingAmountInNoor, facts.EstimatedCarrierCostIrr, facts.RequestPostexPackaging, lines, group.Totals,
                facts.ShippingSnapshot);
        }).ToArray();
        batch.SetQuote(QuoteVersion, ExpiresAtUtc, ShippingAddress.ToAddress(Quote.AddressVersion), Quote.AddressVersion, groups, Quote.Totals);
    }
}

public sealed record BatchOrder(string GroupKey, Guid CartId, Guid[] PurchaseIds, bool Synchronized);
public sealed record BatchGateway(Guid TopUpRequestId, string ClientReferenceId, decimal AmountRial);
public sealed record BatchPayment(BatchView Batch, BatchGateway? TopUp);
public sealed record BatchView(Guid BatchId, string Status, string? ReasonCode, Guid? QuoteVersion,
    DateTime? ExpiresAtUtc, BatchQuote? Quote, Guid? TopUpRequestId, string? TopUpStatus,
    bool IsExceptionalConfirmation, string SyncStatus, BatchOrder[] Orders)
{
    public static Guid[] Ids(CheckoutBatchGroup g) =>
        g.Items.Select(i => CartPurchaseIds.For(g.CartId, i.ExternalItemId).Value).ToArray();

    public static BatchView From(CheckoutBatchRead read)
    {
        var (b, top, carts) = read;
        var groups = b.Groups.OrderBy(g => g.GroupKey, StringComparer.Ordinal).ToArray();
        var quote = b.Totals is null ? null : new BatchQuote(b.CouponCode, b.ShippingAddress?.Version,
            groups.Select(g => new BatchGroup(g.GroupKey, g.ShippingOriginId, g.ShippingOriginLabel, g.ShippingRuleLabel,
                g.Items.Select(i => new BatchLine(CheckoutBatch.ItemTypeKey(i.Type), i.ExternalItemId, i.ParentExternalId,
                    i.Quantity, i.Title, i.BasePriceInNoor, i.ItemDiscountInNoor, i.CouponDiscountInNoor,
                    i.PriceInNoor)).ToArray(), g.Totals)).ToArray(), b.Totals);
        return new(b.Id, b.Status.ToString(), b.ReasonCode, b.QuoteVersion, b.ExpiresAtUtc, quote,
            top?.Id.Value, top?.Status.ToString(), top?.IsExceptionalConfirmation ?? false, b.SyncStatus.ToString(),
            b.Status != CheckoutBatchStatus.Paid ? [] : groups.Select(g => new BatchOrder(g.GroupKey,
                g.CartId, Ids(g), carts.Single(c => c.Id == g.CartId).Synchronized)).ToArray());
    }
}

public sealed record BatchIssue(string Type, string ExternalId, string? GroupKey, string Reason, int? AvailableQuantity);
public sealed record BatchError(string Code, string Error, Guid? BatchId, BatchIssue[] Lines);
public sealed class ReservationException(BatchError error, int? httpStatus = null) : Exception(error.Code)
{
    public BatchError Error => error;
    public int? HttpStatus => httpStatus;
}

public interface IBatchReservations
{
    Task<BatchPreview> Preview(CheckoutBatch batch, CancellationToken ct);
    Task<ReservedBatch> Prepare(CheckoutBatch batch, CancellationToken ct);
    Task Transition(CheckoutBatch batch, string action, CancellationToken ct);
}

