using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

public sealed record BatchFunds(ProvisionedUserWallet Wallet, Account? System, decimal Rate, bool Eligible);
public sealed record BatchWrite(TopUpRequest? Charge = null, IReadOnlyList<CartPaymentRecords>? Payments = null);

public interface IBatchTransaction
{
    Task Run(CheckoutBatch expected, Action<CheckoutBatch> change, CancellationToken ct);
    Task Pay(CheckoutBatch expected, Func<CheckoutBatch, TopUpRequest?, BatchFunds, BatchWrite> change,
        CancellationToken ct);
}

public static class BatchSettlement
{
    public static BatchWrite Apply(CheckoutBatch b, TopUpRequest? top, BatchFunds funds)
    {
        if (b.ExpiresAtUtc <= DateTime.UtcNow)
        {
            b.Close(CheckoutBatchStatus.Expired, "RESERVATION_EXPIRED");
            return new();
        }
        if (!funds.Eligible || funds.Wallet.Wallet.UserId != b.BuyerId)
        {
            b.Close(CheckoutBatchStatus.Failed, "ITEM_UNAVAILABLE");
            return new();
        }
        var version = b.QuoteVersion!.Value;
        var total = b.Totals!.PriceInNoor;
        var deficit = decimal.Ceiling(total - funds.Wallet.Wallet.TotalBalance);
        if (b.Status == CheckoutBatchStatus.Ready && top is null)
        {
            if (deficit > 0)
            {
                var charge = TopUpRequest.CreateGateway(b.BuyerId, deficit, funds.Rate, b.ScopeId);
                b.AwaitTopUp(version, charge);
                return new(charge);
            }
            b.BeginFinalizing(version);
            return new();
        }
        if (top is not null && (top.UserId != b.BuyerId || top.ScopeId != b.ScopeId ||
            top.CheckoutBatchId != b.Id || top.AmountNoor <= 0 || top.AmountNoor > total ||
            top.RialPerNoorSnapshot is not > 0 || top.AmountRial != top.AmountNoor * top.RialPerNoorSnapshot ||
            top.IsExceptionalConfirmation || top.IsUnderReview || top.Status != TopUpStatus.Confirmed))
        {
            if (top.Status != TopUpStatus.Pending || top.IsUnderReview)
            {
                var (status, reason) = CloseOutcomeForTopUp(top);
                b.Close(status, reason);
            }
            return new();
        }
        if (deficit > 0)
        {
            b.Close(CheckoutBatchStatus.Failed, "INSUFFICIENT_BALANCE");
            return new();
        }
        if (b.Status == CheckoutBatchStatus.AwaitingTopUp)
        {
            b.BeginFinalizing(version, top);
            return new();
        }
        if (b.Status != CheckoutBatchStatus.Finalizing)
        {
            throw new InvalidOperationException();
        }
        return new(Payments: CartPayment.ApplyBatch(b, version, funds.Wallet, funds.System, funds.Rate));
    }

    public static (CheckoutBatchStatus Status, string ReasonCode) CloseOutcomeForTopUp(TopUpRequest top)
    {
        if (top.IsExceptionalConfirmation)
        {
            return (CheckoutBatchStatus.Failed, "TOPUP_EXCEPTIONAL");
        }

        if (top.Status == TopUpStatus.ManuallyRefunded)
        {
            return (CheckoutBatchStatus.Failed, "TOPUP_REFUNDED");
        }

        if (top.IsUnderReview || top.Status is TopUpStatus.UnderReview or TopUpStatus.Unresolved)
        {
            return (CheckoutBatchStatus.Review, "TOPUP_REVIEW");
        }

        if (top.Status == TopUpStatus.Rejected)
        {
            return (CheckoutBatchStatus.Failed, "TOPUP_REJECTED");
        }

        if (top.Status == TopUpStatus.Pending)
        {
            return (CheckoutBatchStatus.Failed, CartErrorCodes.BatchReplaced);
        }

        return (CheckoutBatchStatus.Review, "TOPUP_REVIEW");
    }
}


