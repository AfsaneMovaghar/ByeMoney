using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Wallet.DTOs;
using ByeMoney.Domain.Common.Exceptions;
using ByeMoney.Domain.Resources;
using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Application.Modules.Wallet.Services;
using ByeMoney.Domain.Modules.Wallet.Accounts;
using ByeMoney.Domain.Modules.Wallet.Ledgers;
using ByeMoney.Domain.Modules.Wallet.Wallets;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

public static class CartPayment
{
    public static CartPaymentRecords Apply(
        Cart cart,
        ProvisionedUserWallet wallet,
        Account? system,
        decimal? referenceRate = null)
    {
        if (cart.Status is not (CartStatus.Ready or CartStatus.AwaitingTopUp))
        {
            throw new InvalidOperationException();
        }

        if (!cart.CanFreezeSalesSnapshot())
        {
            throw new DomainException(CartErrors.StaleQuote);
        }

        if (cart.Total < 0 ||
            cart.Items.Any(x => x.AllocatedAmountInNoor < 0 ||
                decimal.Truncate(x.AllocatedAmountInNoor) != x.AllocatedAmountInNoor ||
                x.AllocatedAmountInNoor > x.LineTotalInNoor) ||
            cart.Items.Sum(x => x.AllocatedAmountInNoor) + cart.ShippingAmountInNoor != cart.Total)
        {
            throw new ArgumentException(nameof(cart));
        }

        var items = cart.Items;
        var partAmounts = items.Select(x => x.AllocatedAmountInNoor)
            .Append(cart.ShippingAmountInNoor)
            .ToArray();
        var giftShares = new decimal[partAmounts.Length];
        if (cart.Total > 0)
        {
            ArgumentNullException.ThrowIfNull(system);
            LedgerScopeGuard.EnsureSameScope(wallet.Account, system, wallet.Wallet);
            if (wallet.Account.ScopeId != cart.ScopeId)
            {
                throw new DomainException(DomainErrors.Ledger_AccountsMustShareScope);
            }

            var debitResult = wallet.Wallet.Debit(cart.Total, WalletDebitPurpose.Purchase);
            giftShares = PaymentShareAllocator.SplitGift(debitResult.GiftDebited, partAmounts);
        }

        var records = Records(cart, wallet, system, referenceRate, partAmounts, giftShares);
        cart.MarkPaid();
        return records;
    }

    public static IReadOnlyList<CartPaymentRecords> ApplyBatch(
        CheckoutBatch batch, Guid version, ProvisionedUserWallet wallet, Account? system, decimal referenceRate)
    {
        var carts = batch.MarkPaid(version);
        var amounts = carts.SelectMany(c => c.Items.Select(x => x.AllocatedAmountInNoor)
            .Append(c.ShippingAmountInNoor)).ToArray();
        var total = batch.Totals!.PriceInNoor;
        if (amounts.Any(x => x < 0 || decimal.Truncate(x) != x) || amounts.Sum() != total ||
            carts.Any(c => !c.CanFreezeSalesSnapshot()) || wallet.Account.ScopeId != batch.ScopeId)
        {
            throw new InvalidOperationException();
        }

        var gifts = new decimal[amounts.Length];
        if (total > 0)
        {
            ArgumentNullException.ThrowIfNull(system);
            LedgerScopeGuard.EnsureSameScope(wallet.Account, system, wallet.Wallet);
            var debit = wallet.Wallet.Debit(total, WalletDebitPurpose.Purchase);
            gifts = PaymentShareAllocator.SplitGift(debit.GiftDebited, amounts);
        }

        var result = new List<CartPaymentRecords>();
        var start = 0;
        foreach (var child in carts)
        {
            var end = start + child.Items.Count + 1;
            result.Add(Records(child, wallet, system, referenceRate, amounts[start..end], gifts[start..end])
                with { Order = child });
            start = end;
        }
        return result;
    }

    private static CartPaymentRecords Records(Cart cart, ProvisionedUserWallet wallet, Account? system,
        decimal? referenceRate, decimal[] partAmounts, decimal[] giftShares)
    {
        var items = cart.Items;
        var ledgerEntries = new List<LedgerEntry>();
        for (var i = 0; i < partAmounts.Length; i++)
        {
            if (partAmounts[i] <= 0)
            {
                continue;
            }

            var referenceId = i < items.Count
                ? CartPurchaseIds.For(cart.Id, items[i].ExternalItemId).Value.ToString()
                : cart.Id.ToString();
            AddLedgerPair(ledgerEntries, wallet, system!, cart.Id, referenceId, giftShares[i], LedgerBalanceType.Gift);
            AddLedgerPair(
                ledgerEntries, wallet, system!, cart.Id, referenceId, partAmounts[i] - giftShares[i], LedgerBalanceType.Regular);
        }

        var purchases = new List<CoursePurchase>();
        var physicalPurchases = new List<PhysicalProductPurchase>();

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var amount = item.AllocatedAmountInNoor;
            var shares = new PaymentShares(amount - giftShares[i], giftShares[i]);
            var purchaseIdGuid = CartPurchaseIds.For(cart.Id, item.ExternalItemId).Value;

            if (item.ItemType == ProductItemType.Product)
            {
                // نمونهٔ مستقل تا ParcelFacts بین قلم سبد و خرید جدید مشترک نماند.
                var parcel = item.Parcel is { } facts ? facts with { } : null;
                var physicalPurchase = PhysicalProductPurchase.Create(
                    new PhysicalProductPurchaseId(purchaseIdGuid),
                    cart.Id,
                    cart.BuyerId,
                    item.ExternalItemId,
                    item.Title,
                    item.Quantity,
                    item.PriceInNoor,
                    amount,
                    cart.ScopeId,
                    parcel,
                    referenceRate,
                    item.ItemDiscountInNoor,
                    item.CouponDiscountInNoor,
                    item.UnitSupplyCostAmount,
                    item.UnitSupplyCostCurrency,
                    item.ParentExternalId);

                if (amount == 0)
                {
                    physicalPurchase.MarkFree(cart.Id);
                }
                else
                {
                    physicalPurchase.MarkDebited(cart.Id);
                }

                physicalPurchase.RecordPaymentShares(shares);
                physicalPurchases.Add(physicalPurchase);
            }
            else
            {
                var snapshot = ProductSnapshot.Create(
                    item.ExternalItemId,
                    item.Title,
                    amount,
                    isFree: amount == 0,
                    referenceRialPerNoorAtPurchaseTime: referenceRate,
                    itemType: item.ItemType,
                    externalParentId: item.ParentExternalId);

                var purchase = CoursePurchase.Create(
                    cart.BuyerId,
                    snapshot,
                    cart.ScopeId,
                    amount == 0,
                    freeReason: amount == 0 ? cart.AdminFreeReason : null,
                    purchaseId: new CoursePurchaseId(purchaseIdGuid));

                purchase.AttachToCart(cart.Id);
                if (purchase.IsFree)
                {
                    purchase.MarkFree(cart.Id);
                }
                else
                {
                    purchase.MarkDebited(cart.Id);
                }

                purchase.RecordPaymentShares(shares);
                purchases.Add(purchase);
            }
        }

        return new CartPaymentRecords(purchases, physicalPurchases, ledgerEntries);
    }

    private static void AddLedgerPair(
        List<LedgerEntry> entries,
        ProvisionedUserWallet wallet,
        Account system,
        Guid transactionId,
        string referenceId,
        decimal amount,
        LedgerBalanceType balanceType)
    {
        if (amount <= 0)
        {
            return;
        }

        entries.Add(LedgerEntry.Create(
            wallet.Account.Id, -amount, transactionId, LedgerReferenceType.Purchase, referenceId, balanceType: balanceType));
        entries.Add(LedgerEntry.Create(
            system.Id, amount, transactionId, LedgerReferenceType.Purchase, referenceId, balanceType: balanceType));
    }
}
