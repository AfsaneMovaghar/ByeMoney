using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Wallet;
using ByeMoney.Domain.Modules.Wallet.TopUps;

namespace ByeMoney.Domain.Modules.Purchases;

public sealed class CheckoutBatch
{
    private readonly List<CheckoutBatchGroup> _groups = [];
    private CartItemInput[] _selection = [];

    public Guid Id { get; private set; }
    public UserId BuyerId { get; private set; }
    public string BuyerExternalUserId { get; private set; } = null!;
    public string ScopeId { get; private set; } = null!;
    public string? CouponCode { get; private set; }
    public bool UseShippingFacts { get; private set; }
    public IReadOnlyList<CartItemInput> Selection => Array.AsReadOnly(_selection);
    public IReadOnlyList<CheckoutBatchGroup> Groups => _groups.AsReadOnly();
    public Guid? QuoteVersion { get; private set; }
    public CheckoutBatchTotals? Totals { get; private set; }
    public ShippingAddress? ShippingAddress { get; private set; }
    public Guid? PaymentOperationId { get; private set; }
    public CheckoutBatchStatus Status { get; private set; }
    public CheckoutBatchSyncStatus SyncStatus { get; private set; }
    public string? ReasonCode { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public int RecoveryAttempts { get; private set; }
    public DateTime? NextAttemptAtUtc { get; private set; }
    public string? LastRecoveryErrorCode { get; private set; }
    public uint Version { get; private set; }

    private CheckoutBatch()
    {
    }

    public static CheckoutBatch Create(Guid id, Guid buyerId, string externalUserId, string scopeId,
        IEnumerable<CartItemInput> items, string? couponCode, bool useShippingFacts = false)
    {
        var selection = Normalize(items);
        var code = string.IsNullOrWhiteSpace(couponCode) ? null : couponCode.Trim().ToUpperInvariant();
        if (id == Guid.Empty || buyerId == Guid.Empty || string.IsNullOrWhiteSpace(externalUserId) ||
            externalUserId.Length > 100 || code?.Length > 100 ||
            selection.Length is < 1 or > 100 || selection.Any(InvalidItem) ||
            selection.DistinctBy(x => (x.Type, x.ExternalId)).Count() != selection.Length ||
            selection.Where(x => x.Type != ProductItemType.Product)
                .GroupBy(x => x.ExternalId, StringComparer.Ordinal).Any(x => x.Count() > 1))
        {
            throw new ArgumentException("Invalid checkout batch selection or identity.");
        }

        var now = DateTime.UtcNow;
        return new CheckoutBatch
        {
            Id = id,
            BuyerId = new UserId(buyerId),
            BuyerExternalUserId = externalUserId,
            ScopeId = FinancialScope.Require(scopeId),
            CouponCode = code,
            UseShippingFacts = useShippingFacts,
            _selection = selection,
            Status = CheckoutBatchStatus.Preparing,
            CreatedAtUtc = now,
            UpdatedAtUtc = now,
            ExpiresAtUtc = now.AddMinutes(30)
        };
    }

    public bool Matches(CheckoutBatch other) =>
        BuyerId == other.BuyerId && BuyerExternalUserId == other.BuyerExternalUserId &&
        ScopeId == other.ScopeId && CouponCode == other.CouponCode && _selection.SequenceEqual(other._selection);

    public void SetQuote(Guid version, DateTime reservationExpiresAtUtc, ShippingAddress address,
        string addressVersion, IReadOnlyList<CheckoutBatchGroupQuote> quotes, CheckoutBatchTotals totals)
    {
        RequireStatus(CheckoutBatchStatus.Preparing);
        var expires = reservationExpiresAtUtc < ExpiresAtUtc ? reservationExpiresAtUtc : ExpiresAtUtc;
        if (version == Guid.Empty || reservationExpiresAtUtc.Kind != DateTimeKind.Utc ||
            expires <= DateTime.UtcNow || !address.IsValid() || string.IsNullOrWhiteSpace(address.CityDocumentId) ||
            address.Version != addressVersion || quotes.Count(x => x.ShippingOriginId is not null) < 2 ||
            quotes.DistinctBy(x => x.GroupKey).Count() != quotes.Count ||
            quotes.DistinctBy(x => x.CartId).Count() != quotes.Count ||
            quotes.DistinctBy(x => x.ReservationId).Count() != quotes.Count)
        {
            throw new ArgumentException("Invalid checkout batch quote.");
        }

        var selected = Normalize(quotes.SelectMany(x => x.Items)
            .Select(x => new CartItemInput(x.ExternalItemId, x.Type, x.Quantity)));
        if (!_selection.SequenceEqual(selected))
        {
            throw new ArgumentException("Checkout batch quote does not match the selection.", nameof(quotes));
        }

        var groups = quotes.Select(x => CheckoutBatchGroup.Freeze(this, x, address)).ToArray();
        if (totals != CheckoutBatchTotals.For(groups))
        {
            throw new ArgumentException("Checkout batch totals do not match the groups.", nameof(totals));
        }

        _groups.AddRange(groups);
        QuoteVersion = version;
        ShippingAddress = address;
        Totals = totals;
        ExpiresAtUtc = expires;
        MoveTo(CheckoutBatchStatus.Ready);
    }

    public void AwaitTopUp(Guid version, TopUpRequest topUp)
    {
        RequireStatus(CheckoutBatchStatus.Ready);
        RequireCurrentQuote(version);
        if (topUp.Status != TopUpStatus.Pending || topUp.AmountNoor > Totals!.PriceInNoor)
        {
            throw new InvalidOperationException("Invalid checkout batch top-up.");
        }

        topUp.AttachToCheckoutBatch(this);
        MoveTo(CheckoutBatchStatus.AwaitingTopUp);
    }

    public void BeginFinalizing(Guid version, TopUpRequest? topUp = null)
    {
        RequireCurrentQuote(version);
        var canFinalize = Status switch
        {
            CheckoutBatchStatus.Ready => topUp is null,
            CheckoutBatchStatus.AwaitingTopUp => topUp?.CheckoutBatchId == Id &&
                topUp.Status == TopUpStatus.Confirmed && !topUp.IsExceptionalConfirmation,
            _ => false
        };

        if (!canFinalize)
        {
            throw new InvalidOperationException("Checkout batch cannot enter finalization.");
        }

        MoveTo(CheckoutBatchStatus.Finalizing);
    }

    public IReadOnlyList<Cart> MarkPaid(Guid version)
    {
        RequireStatus(CheckoutBatchStatus.Finalizing);
        RequireCurrentQuote(version);
        var carts = _groups.OrderBy(g => g.GroupKey, StringComparer.Ordinal).Select(group =>
        {
            var cart = group.CreateQuotedCart(this, ShippingAddress);
            cart.MarkPaidForBatch(Id, group.ReservationId);
            return cart;
        }).ToArray();

        PaymentOperationId = Id;
        SyncStatus = CheckoutBatchSyncStatus.CommitPending;
        MoveTo(CheckoutBatchStatus.Paid);
        return carts;
    }

    public void Close(CheckoutBatchStatus status, string? reasonCode)
    {
        var canClose = status switch
        {
            CheckoutBatchStatus.Cancelled => Status is CheckoutBatchStatus.Preparing or CheckoutBatchStatus.Ready,
            CheckoutBatchStatus.Expired => IsActive && ExpiresAtUtc <= DateTime.UtcNow,
            CheckoutBatchStatus.Failed => IsActive,
            CheckoutBatchStatus.Review => Status is CheckoutBatchStatus.AwaitingTopUp or CheckoutBatchStatus.Finalizing,
            _ => false
        };

        if (!canClose || reasonCode?.Length > 100)
        {
            throw new InvalidOperationException("Checkout batch cannot be closed with this outcome.");
        }

        ReasonCode = reasonCode;
        SyncStatus = CheckoutBatchSyncStatus.ReleasePending;
        MoveTo(status);
    }

    public void RecordRecovery(string? errorCode, DateTime? nextAttemptAtUtc, bool manualReview = false)
    {
        var syncPending = SyncStatus is CheckoutBatchSyncStatus.CommitPending or CheckoutBatchSyncStatus.ReleasePending;
        if ((!IsActive && !syncPending) || errorCode?.Length > 100 ||
            (manualReview && (!syncPending || errorCode is null)) ||
            (nextAttemptAtUtc is { } retryAt && retryAt.Kind != DateTimeKind.Utc) ||
            (errorCode is not null && !manualReview && nextAttemptAtUtc is null))
        {
            throw new InvalidOperationException("Invalid checkout batch recovery outcome.");
        }

        RecoveryAttempts++;
        LastRecoveryErrorCode = errorCode;
        NextAttemptAtUtc = nextAttemptAtUtc;
        UpdatedAtUtc = DateTime.UtcNow;
        if (manualReview)
        {
            SyncStatus = CheckoutBatchSyncStatus.ManualReview;
            NextAttemptAtUtc = null;
        }
        else if (syncPending && errorCode is null && nextAttemptAtUtc is null)
        {
            SyncStatus = CheckoutBatchSyncStatus.Synced;
        }
    }

    public bool IsActive => Status is CheckoutBatchStatus.Preparing or CheckoutBatchStatus.Ready or
        CheckoutBatchStatus.AwaitingTopUp or CheckoutBatchStatus.Finalizing;

    private void RequireCurrentQuote(Guid version)
    {
        if (QuoteVersion is null || QuoteVersion != version || ExpiresAtUtc <= DateTime.UtcNow)
        {
            throw new InvalidOperationException("Checkout batch quote has changed or expired.");
        }
    }

    private void RequireStatus(CheckoutBatchStatus status)
    {
        if (Status != status)
        {
            throw new InvalidOperationException("Invalid checkout batch state transition.");
        }
    }

    private void MoveTo(CheckoutBatchStatus status)
    {
        Status = status;
        UpdatedAtUtc = DateTime.UtcNow;
        NextAttemptAtUtc = null;
        LastRecoveryErrorCode = null;
    }

    private static CartItemInput[] Normalize(IEnumerable<CartItemInput> items) => items
        .Select(x => x with { ExternalId = x.ExternalId.Trim() })
        .OrderBy(x => ItemTypeKey(x.Type), StringComparer.Ordinal)
        .ThenBy(x => x.ExternalId, StringComparer.Ordinal)
        .ToArray();

    private static bool InvalidItem(CartItemInput item) =>
        string.IsNullOrWhiteSpace(item.ExternalId) || item.ExternalId.Length > 100 ||
        item.Quantity < 1 || (item.Type != ProductItemType.Product && item.Quantity != 1);

    public static string ItemTypeKey(ProductItemType type) => type switch
    {
        ProductItemType.Course => "course",
        ProductItemType.CourseChapter => "course_chapter",
        ProductItemType.Product => "product",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };
}

