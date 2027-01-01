namespace ByeMoney.Domain.Modules.Purchases;

public sealed record ShipmentParcelSelection(
    string ItemsVersion, int RecommendedBoxTypeId, int RecommendedWeightGrams,
    int BoxTypeId, int TotalWeightGrams, string Provider, string State = "Pending", Guid AttemptId = default);
