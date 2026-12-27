using ByeMoney.Application.Common.Interfaces;
using ByeMoney.Application.Modules.Identity.Users.Interfaces;
using ByeMoney.Domain.Modules.Identity.Users;
using MediatR;
using FluentValidation;
using Microsoft.Extensions.Logging;
using static ByeMoney.Application.Modules.Purchases.Carts.Services.BatchAction;
using static ByeMoney.Domain.Modules.Purchases.CheckoutBatchStatus;
using ByeMoney.Application.Modules.Purchases.Carts.Interfaces;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Domain.Modules.Purchases;
using ByeMoney.Domain.Modules.Wallet.TopUps;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

public enum BatchAction { Preview, Checkout, Active, Get, ByTopUp, Pay, Cancel }

public sealed record BatchRequest(BatchAction Action, Guid Id = default, Guid Version = default,
    BatchItem[]? Items = null, string? Coupon = null, CheckoutReplaceTarget? ReplaceTarget = null) : IRequest<BatchResult>;

public sealed record BatchResult(int Status, BatchView? View = null, BatchPreview? Preview = null,
    BatchPayment? Payment = null, BatchError? Error = null);

public sealed class BatchValidator : AbstractValidator<BatchRequest>
{
    public BatchValidator()
    {
        RuleLevelCascadeMode = CascadeMode.Stop;
        ClassLevelCascadeMode = CascadeMode.Stop;
        RuleFor(x => x.Action).IsInEnum();
        RuleFor(x => x.Id).NotEmpty().When(x => x.Action is not (Preview or Active));
        RuleFor(x => x.Version).NotEmpty().When(x => x.Action == Pay);
        When(x => x.Action is Preview or Checkout, () =>
        {
            RuleFor(x => x.Coupon).MaximumLength(100);
            RuleFor(x => x.Items).Must(items => items is { Length: > 0 and <= 100 } &&
                items.All(i => i is not null && !string.IsNullOrWhiteSpace(i.ExternalId) &&
                    i.ExternalId.Length <= 100 && (i.Type == "product" ? i.Quantity > 0 :
                        i.Type is "course" or "course_chapter" && i.Quantity == 1))).WithMessage(CartErrors.Invalid);
            RuleFor(x => x.ReplaceTarget)
                .Null()
                .When(x => x.Action == Preview, ApplyConditionTo.CurrentValidator)
                .WithMessage(CartErrors.Invalid);
            RuleFor(x => x.ReplaceTarget)
                .Must(CheckoutReplaceTarget.IsValid)
                .When(x => x.Action == Checkout, ApplyConditionTo.CurrentValidator)
                .WithMessage(CartErrors.Invalid);
        });
    }
}

public sealed class BatchHandler(ICurrentUserService current, IUserRepository users, ICheckoutBatchStore store,
    IBatchReservations reservations, BatchProcessor processor, CheckoutReplacementCoordinator replacement,
    ILogger<BatchHandler> logger, FactsCheckoutPricing? factsPricing = null, ShippingFactsOptions? factsOptions = null)
    : IRequestHandler<BatchRequest, BatchResult>
{
    public async Task<BatchResult> Handle(BatchRequest r, CancellationToken ct)
    {
        var buyer = current.UserId ?? throw new UnauthorizedAccessException();
        var scope = FinancialScope.TarheElahi;
        BatchResult Error(int status, string code, string message) =>
            new(status, Error: new(code, message, r.Id == Guid.Empty || r.Action == ByTopUp ? null : r.Id, []));
        try
        {
            var fresh = false;
            if (r.Action is Preview or Checkout)
            {
                var user = await users.GetByIdAsync(new UserId(buyer), ct);
                if (user is not { IsActive: true })
                {
                    return Error(403, "BATCH_INVALID", CartErrors.Invalid);
                }
                CheckoutBatch candidate;
                try
                {
                    candidate = CheckoutBatch.Create(r.Action == Preview ? Guid.NewGuid() : r.Id, buyer,
                        user.ExternalUserId, scope, r.Items!.Select(i =>
                            new CartItemInput(i.ExternalId, BatchItem.Parse(i.Type), i.Quantity)), r.Coupon, factsOptions?.Enabled == true);
                }
                catch (ArgumentException)
                {
                    return Error(400, "BATCH_INVALID", CartErrors.Invalid);
                }
                if (r.Action == Preview)
                {
                    return new(200, Preview: candidate.UseShippingFacts
                        ? await factsPricing!.PreviewAsync(candidate, ct)
                        : await reservations.Preview(candidate, ct));
                }

                var allowed = await replacement.EnsureCanStartAsync(
                    buyer,
                    scope,
                    CheckoutReplaceTarget.BatchType,
                    r.Id,
                    r.ReplaceTarget,
                    ct);
                if (allowed.IsFailure)
                {
                    if (allowed.ErrorCode == CartErrorCodes.Unavailable)
                    {
                        return Error(503, CartErrorCodes.BatchUnavailable, allowed.ErrorMessage ?? CartErrors.Unavailable);
                    }

                    var blockingId = (allowed as CheckoutBlockingFailure)?.BlockingBatchId;
                    var errorCode = allowed.ErrorCode ?? CartErrorCodes.BatchConflict;
                    return new(409, Error: new(errorCode, allowed.ErrorMessage ?? CartErrors.Conflict, blockingId ?? r.Id, []));
                }

                var created = await store.CreateAsync(candidate, ct);
                if (!created.IsSuccess)
                {
                    if (created.ErrorCode is CartErrorCodes.BatchUnavailable or CartErrorCodes.Unavailable)
                    {
                        return Error(503, CartErrorCodes.BatchUnavailable, created.ErrorMessage ?? CartErrors.Unavailable);
                    }

                    return Error(409, created.ErrorCode ?? CartErrorCodes.BatchConflict, CartErrors.Conflict);
                }
                fresh = ReferenceEquals(candidate, created.Value);
            }

            var read = r.Action switch
            {
                Active => await store.FindActiveAsync(buyer, scope, ct),
                ByTopUp => await store.FindByTopUpAsync(r.Id, buyer, scope, ct),
                _ => await store.FindAsync(r.Id, buyer, scope, ct)
            };
            if (read is null)
            {
                return r.Action == Active ? new(204) : Error(404, "BATCH_NOT_FOUND", CartErrors.NotFound);
            }
            if (r.Action == Pay && read.Batch.QuoteVersion != r.Version)
            {
                return Error(409, "QUOTE_CHANGED", CartErrors.StaleQuote);
            }
            if (r.Action == Cancel && read.Batch.Status is not (Preparing or Ready or Cancelled))
            {
                return Error(409, CartErrorCodes.BatchConflict, CartErrors.Conflict);
            }
            if (r.Action is Pay or Cancel || r.Action == Checkout && read.Batch.Status == Preparing)
            {
                read = await processor.Process(read, ct, r.Action == Pay ? r.Version : null, r.Action == Cancel, true);
            }
            var b = read.Batch;
            var view = BatchView.From(read);
            if (r.Action == Pay)
            {
                var gateway = b.Status == AwaitingTopUp && b.ExpiresAtUtc > DateTime.UtcNow &&
                    read.TopUp is { Status: TopUpStatus.Pending, IsUnderReview: false } t
                    ? new BatchGateway(t.Id.Value, t.ClientReferenceCode, t.AmountRial!.Value) : null;
                return new(b.Status == Finalizing || b.Status == AwaitingTopUp && gateway is null ? 202 : 200,
                    Payment: new(view, gateway));
            }
            if (r.Action == Cancel && b.Status != Cancelled)
            {
                return Error(409, CartErrorCodes.BatchConflict, CartErrors.Conflict);
            }
            var pending = r.Action == Cancel && b.SyncStatus == CheckoutBatchSyncStatus.ReleasePending ||
                r.Action == Checkout && b.Status == Preparing;
            return new(pending ? 202 : fresh && b.Status == Ready ? 201 : 200, View: view);
        }
        catch (ReservationException ex)
        {
            return new(ex.HttpStatus ?? (ex.Error.Code == "BATCH_INVALID" ? 400 : 409), Error: ex.Error);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogError(ex, "Batch request failed {Action} {Id}", r.Action, r.Id);
            return Error(503, "BATCH_UNAVAILABLE", CartErrors.Unavailable);
        }
    }
}

