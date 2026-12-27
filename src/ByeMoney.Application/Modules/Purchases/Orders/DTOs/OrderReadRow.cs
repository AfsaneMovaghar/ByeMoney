namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

public sealed record OrderReadRow(Guid BuyerId, OrderDetails Details,
    IReadOnlyList<ByeMoney.Domain.Modules.Wallet.TopUps.TopUpRequest>? GatewayTopUps = null);
