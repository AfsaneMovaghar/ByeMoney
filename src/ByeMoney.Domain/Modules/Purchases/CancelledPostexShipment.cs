namespace ByeMoney.Domain.Modules.Purchases;

public sealed record CancelledPostexItem(
    Guid PurchaseId, string? TrackingCode, string? TrackingUrl, DateTime? ShippedAtUtc,
    DateTime? CarrierReturnedAtUtc, int? CarrierParcelQuantity);

public sealed record CancelledPostexShipment(
    string ParcelId, int StatusCode, int ParentCode, DateTime ResetAtUtc, Guid ResetBy,
    string Reason, decimal? CostIrr, string? Currency, DateTime? CostRecordedAtUtc,
    IReadOnlyList<CancelledPostexItem> Items,
    DateTime? RefundConfirmedAtUtc = null, Guid? RefundConfirmedBy = null,
    string? RefundEvidence = null, string? CancellationRequestNumber = null,
    DateTime? CancellationConfirmedAtUtc = null, Guid? CancellationConfirmedBy = null)
{
    public bool IsCancellationConfirmed => ParentCode == PhysicalProductPurchase.CanceledParentCode &&
        (StatusCode == PhysicalProductPurchase.CancelledDispatchStatusCode ||
         (StatusCode == PhysicalProductPurchase.CancellationRequestedStatusCode && CancellationConfirmedAtUtc.HasValue));

    public string CancellationStatus => IsCancellationConfirmed
        ? "ConfirmedCancelled"
        : "PendingCancellationConfirmation";
}
