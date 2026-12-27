using ByeMoney.Domain.Common.Generic;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Application.Modules.Wallet.Commands.CreateTopUpRequest;

namespace ByeMoney.Application.Modules.Purchases.Carts.Interfaces;

public interface ICartStore
{
    Task<Cart?> FindAsync(Guid id, Guid buyerId, CancellationToken ct);
    Task<Cart?> FindActiveAsync(Guid buyerId, string scopeId, CancellationToken ct);
    Task<Cart?> FindByTopUpAsync(Guid topUpId, Guid buyerId, CancellationToken ct);
    Task<IAsyncDisposable> AcquireBuyerPrepareLockAsync(Guid buyerId, CancellationToken ct);
    Task<Result<Cart>> CreateAsync(Cart cart, CancellationToken ct);
    Task<Result<Cart>> CancelAsync(Guid id, Guid buyerId, CancellationToken ct);
    Task<Result<Cart>> CloseReplacedCartAsync(Guid id, Guid buyerId, Guid reservationId, bool expired, CancellationToken ct);
    Task<Result<Cart>> ReopenAsync(Guid id, Guid buyerId, Guid reservationId, CancellationToken ct);
    Task<Cart> SetQuoteAsync(Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items, Guid reservationId, CancellationToken ct);
    Task<Cart> SetQuoteAsync(Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items, decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress, Guid reservationId, CancellationToken ct);
    Task<Cart> SetQuoteAsync(Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items, decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress, string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId, Guid reservationId, CancellationToken ct);
    Task<Cart> SetQuoteAsync(
        Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress,
        string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId,
        decimal? packagingAmountInNoor, decimal? estimatedCarrierCostIrr,
        Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress, shippingOriginId, shippingOriginLabel, shippingOriginCityId, reservationId, ct);
    Task<Cart> SetQuoteAsync(
        Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress,
        string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId,
        decimal? packagingAmountInNoor, decimal? estimatedCarrierCostIrr,
        bool requestPostexPackaging,
        Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress, shippingOriginId, shippingOriginLabel, shippingOriginCityId, packagingAmountInNoor, estimatedCarrierCostIrr, reservationId, ct);
    Task<Cart> SetQuoteAsync(
        Guid id, Guid buyerId, IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor, string? shippingRuleLabel, ShippingAddress? shippingAddress,
        string? shippingOriginId, string? shippingOriginLabel, int? shippingOriginCityId,
        decimal? packagingAmountInNoor, decimal? estimatedCarrierCostIrr,
        bool requestPostexPackaging,
        CartShippingSnapshot? shippingSnapshot,
        Guid reservationId, CancellationToken ct) =>
        SetQuoteAsync(id, buyerId, items, shippingAmountInNoor, shippingRuleLabel, shippingAddress, shippingOriginId, shippingOriginLabel, shippingOriginCityId, packagingAmountInNoor, estimatedCarrierCostIrr, requestPostexPackaging, reservationId, ct);
    Task<Result<Cart>> PayAsync(
        Guid id,
        Guid buyerId,
        Guid reservationId,
        CancellationToken ct,
        decimal? referenceRate = null);
    Task<Result<Cart>> PayAsync(
        Guid id,
        Guid buyerId,
        Guid reservationId,
        CancellationToken ct,
        decimal? referenceRate,
        decimal? expectedTotalInNoor);
    Task<Result<CreateTopUpRequestResponse>> CreateTopUpAsync(Guid id, Guid buyerId, CancellationToken ct);
    Task<Result<CreateTopUpRequestResponse>> CreateTopUpAsync(Guid id, Guid buyerId, CancellationToken ct, Guid? reservationId) =>
        CreateTopUpAsync(id, buyerId, ct);
    Task<Result<CreateTopUpRequestResponse>> CreateTopUpAsync(
        Guid id, Guid buyerId, CancellationToken ct, Guid? reservationId, decimal? expectedTotalInNoor);
    Task FailAsync(Guid id, Guid buyerId, bool expired, Guid reservationId, CancellationToken ct);
    Task FailPreparingAsync(Guid id, Guid buyerId, Guid reservationId, CancellationToken ct) =>
        FailAsync(id, buyerId, false, reservationId, ct);
    Task RecordSynchronizationAsync(Guid id, Guid buyerId, bool succeeded, string? errorCode, Guid reservationId, CancellationToken ct);
    Task<IReadOnlyList<Cart>> GetPendingAsync(CancellationToken ct);
}

