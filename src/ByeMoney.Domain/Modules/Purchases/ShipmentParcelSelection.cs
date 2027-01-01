namespace ByeMoney.Domain.Modules.Purchases;

public sealed record ShipmentParcelSelection(
    string ItemsVersion, int RecommendedBoxTypeId, int RecommendedWeightGrams,
    int BoxTypeId, int TotalWeightGrams, string Provider, string State = ShipmentParcelSelection.PendingState, Guid AttemptId = default)
{
    public const string PendingState = "Pending";
    public const string SubmittedState = "Submitted";
    public const string UnverifiedState = "Unverified";
}
