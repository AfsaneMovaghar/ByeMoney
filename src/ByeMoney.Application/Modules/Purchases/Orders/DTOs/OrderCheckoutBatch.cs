namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

public sealed record OrderCheckoutBatch(Guid Id, int OrderCount, decimal TotalInNoor);