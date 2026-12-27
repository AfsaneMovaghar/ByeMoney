using System.Text.Json.Serialization;

namespace ByeMoney.Application.Modules.Purchases.Carts.DTOs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CheckoutReplaceTarget(
    string Type,
    Guid Id,
    Guid? QuoteVersion = null,
    string? ExpectedStatus = null,
    Guid? ExpectedTopUpRequestId = null,
    Guid? ExpectedReservationId = null)
{
    public const string CartType = "cart";
    public const string BatchType = "batch";

    public static bool IsValid(CheckoutReplaceTarget? target)
    {
        if (target is null)
        {
            return true;
        }

        if (target.Id == Guid.Empty)
        {
            return false;
        }

        if (string.Equals(target.Type, CartType, StringComparison.Ordinal))
        {
            return target.QuoteVersion is null &&
                   target.ExpectedReservationId is { } reservationId &&
                   reservationId != Guid.Empty &&
                   (target.ExpectedStatus is null ||
                    target.ExpectedStatus is "Preparing" or "Ready" or "AwaitingTopUp");
        }

        if (string.Equals(target.Type, BatchType, StringComparison.Ordinal))
        {
            return target.ExpectedReservationId is null &&
                   (target.ExpectedStatus is null ||
                    target.ExpectedStatus is "Preparing" or "Ready" or "AwaitingTopUp");
        }

        return false;
    }
}
