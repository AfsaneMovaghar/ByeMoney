namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

public sealed record AdminOrderGatewayTopUp(
    Guid TopUpRequestId, string ClientReferenceCode, string? BankReferenceNumber,
    string Status, decimal AmountNoor, DateTime CreatedAtUtc, DateTime? ConfirmedAtUtc,
    string? GatewayResultKind, string? ReviewReasonCode, bool IsShared);