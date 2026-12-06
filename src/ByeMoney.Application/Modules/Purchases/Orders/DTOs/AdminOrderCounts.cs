namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

public sealed record AdminOrderCounts(
    int Action,
    int AwaitingShipment,
    int NeedsCarrierAction,
    int InTransit,
    int All,
    int Paid,
    int Pending,
    int Canceled);
