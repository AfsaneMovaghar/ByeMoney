using ByeMoney.Domain.Modules.Identity.Users;
using ByeMoney.Domain.Modules.Wallet;

namespace ByeMoney.Domain.Modules.Purchases;

public sealed class Cart
{
    public Guid Id { get; private set; }
    public string ScopeId { get; private set; } = null!;
    public UserId BuyerId { get; private set; }
    public string BuyerExternalUserId { get; private set; } = null!;

    /// <summary>
    /// اثر انگشت اقلام درخواستی. پیش از دریافت قیمت ردیفی وجود ندارد و همین آرایه تنها سند درخواست
    /// خریدار است؛ پس از قیمت‌گذاری، ردیف‌ها مرجع شناسه و مبلغ‌اند.
    /// </summary>
    public string[] RequestedItemSignatures { get; private set; } = [];
    public CartItemInput[]? FactsSelection { get; private set; }

    public string? CouponCode { get; private set; }
    private readonly List<CartItem> _items = [];

    /// <summary>
    /// ترتیب قطعی (شناسه و سپس نوع) تا تخصیص مبلغ به اقلام قابل بازتولید بماند.
    /// </summary>
    public IReadOnlyList<CartItem> Items => _items
        .OrderBy(x => x.ExternalItemId, StringComparer.Ordinal)
        .ThenBy(x => x.ItemType)
        .ToArray();

    public decimal ItemDiscountInNoor { get; private set; }
    public decimal CouponDiscountInNoor { get; private set; }

    /// <summary>
    /// نسخهٔ snapshot تخفیف و هزینهٔ تأمین روی اقلام.
    /// صفر یعنی سبد قبل از این نسخه quote شده و تخفیف قلم ممکن است پیش‌فرض migration باشد.
    /// </summary>
    public int SalesSnapshotVersion { get; private set; }

    public const int CurrentSalesSnapshotVersion = 1;

    public decimal ShippingAmountInNoor { get; private set; }
    public decimal? PackagingAmountInNoor { get; private set; }
    public bool RequestPostexPackaging { get; private set; }
    public decimal? EstimatedCarrierCostIrr { get; private set; }
    public decimal? ActualCarrierCostIrr { get; private set; }
    public string? ActualCarrierCostCurrency { get; private set; }
    public DateTime? ActualCarrierCostRecordedAtUtc { get; private set; }
    public CancelledPostexShipment? CancelledPostexShipment { get; private set; }
    public ShipmentParcelSelection? ShipmentParcelSelection { get; private set; }
    public void SetShipmentParcelSelection(ShipmentParcelSelection? selection) =>
        ShipmentParcelSelection = selection;

    public string? CancelledPostexParcelId { get; private set; }

    public void ArchiveCancelledPostexShipment(CancelledPostexShipment shipment)
    {
        if (CancelledPostexShipment is not null || Status != CartStatus.Paid)
        {
            throw new InvalidOperationException("Invalid shipment reset state.");
        }

        CancelledPostexParcelId = shipment.ParcelId;
        UpdatedAtUtc = shipment.ResetAtUtc;
        CancelledPostexShipment = shipment with
        {
            CostIrr = ActualCarrierCostIrr ?? shipment.CostIrr,
            Currency = ActualCarrierCostCurrency ?? shipment.Currency,
            CostRecordedAtUtc = ActualCarrierCostRecordedAtUtc ?? shipment.CostRecordedAtUtc
        };
        ActualCarrierCostIrr = null;
        ActualCarrierCostCurrency = null;
        ActualCarrierCostRecordedAtUtc = null;
    }

    public void ConfirmPostexCancellation(Guid actor, DateTime now)
    {
        if (CancelledPostexShipment is not { IsCancellationConfirmed: false, StatusCode: PhysicalProductPurchase.CancellationRequestedStatusCode,
                ParentCode: PhysicalProductPurchase.CanceledParentCode })
        {
            throw new InvalidOperationException("Invalid shipment cancellation state.");
        }

        UpdatedAtUtc = now;
        CancelledPostexShipment = CancelledPostexShipment with
        {
            CancellationConfirmedAtUtc = now,
            CancellationConfirmedBy = actor
        };
    }

    public void ConfirmCancelledPostexRefund(Guid actor, string evidence, DateTime now)
    {
        if (CancelledPostexShipment is not { IsCancellationConfirmed: true } || CancelledPostexShipment.RefundConfirmedAtUtc.HasValue)
        {
            throw new InvalidOperationException("Invalid shipment refund state.");
        }

        UpdatedAtUtc = now;
        CancelledPostexShipment = CancelledPostexShipment with
        {
            RefundConfirmedAtUtc = now,
            RefundConfirmedBy = actor,
            RefundEvidence = evidence
        };
    }
    public string? ShippingRuleLabel { get; private set; }

    /// <summary>
    /// شناسهٔ پایدار مبدأ ارسال (مشترک با استرپی، مثل <c>ramsar</c>)؛ فقط برای سبد دارای کالا فریز می‌شود.
    /// </summary>
    public string? ShippingOriginId { get; private set; }

    /// <summary>
    /// برچسب نمایشی مبدأ در لحظهٔ قیمت‌گذاری. سفارش قدیمی ممکن است فقط شناسه داشته باشد.
    /// </summary>
    public string? ShippingOriginLabel { get; private set; }

    /// <summary>
    /// شناسهٔ شهر مبدأ در لحظهٔ قیمت‌گذاری (فقط مسیر legacy). در پاسخ خریدار و ادمین نمی‌آید.
    /// در مسیر جدید facts مقدار null است و کد شهر فرستنده داخل <see cref="ShippingSnapshot"/> ذخیره می‌شود.
    /// </summary>
    public int? ShippingOriginCityId { get; private set; }

    /// <summary>
    /// تصویر ثابت منطقه، کد مقصد، فرستنده، تنظیمات ارسال و اجزای محاسبه در مسیر جدید facts.
    /// برای سفارش‌های legacy و دیجیتال مقدار null دارد و در پاسخ‌های خریدار/عمومی منتشر نمی‌شود.
    /// </summary>
    public CartShippingSnapshot? ShippingSnapshot { get; private set; }

    public const int ShippingOriginIdMaxLength = 50;
    public const int ShippingOriginLabelMaxLength = 200;

    /// <summary>
    /// آدرس تحویل ثابت‌شدهٔ همین قیمت‌گذاری؛ فقط برای سبد دارای کالا پر می‌شود و با بازگشایی سبد پاک می‌شود.
    /// </summary>
    public ShippingAddress? ShippingAddress { get; private set; }
    public CartStatus Status { get; private set; }
    public Guid? CheckoutBatchId { get; private set; }
    public Guid? TopUpRequestId { get; private set; }
    public Guid ReservationId { get; private set; }
    public bool Synchronized { get; private set; }
    public int SyncAttempts { get; private set; }
    public DateTime? LastSyncAttemptAtUtc { get; private set; }
    public string? LastSyncErrorCode { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime ExpiresAtUtc { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    /// <summary>
    /// شناسهٔ کاربر ادمینی که این سبد را به‌نام خریدار ثبت کرده است؛ برای سبد عادی خریدار خالی است.
    /// </summary>
    public Guid? CreatedByAdminUserId { get; private set; }

    /// <summary>
    /// شناسهٔ کاربر ادمینی که آخرین بار این سفارش را ویرایش کرده است.
    /// </summary>
    public Guid? LastEditedByAdminUserId { get; private set; }

    /// <summary>
    /// ثبت شناسهٔ ادمینی که آخرین تغییر را روی سفارش انجام داده است.
    /// </summary>
    public void MarkLastEditedByAdmin(Guid adminUserId, DateTime editedAtUtc)
    {
        LastEditedByAdminUserId = adminUserId;
        UpdatedAtUtc = editedAtUtc;
    }

    /// <summary>
    /// علت ثبت رایگان ادمین. وقتی پر است، قیمت quote فقط نمایشی است و تخصیص همهٔ اقلام، ارسال و جمع سبد صفرند.
    /// </summary>
    public string? AdminFreeReason { get; private set; }

    public bool IsAdminFree => AdminFreeReason is not null;

    /// <summary>
    /// فقط quote همین نسخه، با تخفیف قلمِ برابر با جمع سبد، مجاز به فریز شدن در خرید است.
    /// سبد قدیمی بعد از migration نسخهٔ صفر و تخفیف قلم پیش‌فرض صفر دارد و نباید پرداخت شود.
    /// </summary>
    public bool CanFreezeSalesSnapshot() =>
        SalesSnapshotVersion == CurrentSalesSnapshotVersion &&
        Items.Sum(x => x.ItemDiscountInNoor) == ItemDiscountInNoor &&
        Items.Sum(x => x.CouponDiscountInNoor) == CouponDiscountInNoor;

    /// <summary>
    /// ثبت یا به‌روزرسانی هزینهٔ واقعی حمل (مثلاً از پاسخ Postex).
    /// اگر مقدار جدید با مقدار قبلی برابر باشد، تغییری ایجاد نمی‌کند (idempotent).
    /// اگر مقدار قبلی وجود داشته و مقدار جدید متفاوت باشد، مقدار جدید را ثبت و مقدار قبلی را برمی‌گرداند تا در لاگ ساختاریافته ثبت شود.
    /// </summary>
    public ActualCarrierCostUpdateResult RecordActualCarrierCost(decimal actualCostIrr, string currency, DateTime recordedAtUtc)
    {
        if (actualCostIrr < 0 || string.IsNullOrWhiteSpace(currency))
        {
            return new ActualCarrierCostUpdateResult(false, false, ActualCarrierCostIrr, ActualCarrierCostCurrency);
        }

        var normalizedCurrency = currency.Trim().ToUpperInvariant();
        if (normalizedCurrency.Length > 10)
        {
            normalizedCurrency = normalizedCurrency[..10];
        }

        var truncatedCost = decimal.Truncate(actualCostIrr);
        var previousCost = ActualCarrierCostIrr;
        var previousCurrency = ActualCarrierCostCurrency;

        if (previousCost.HasValue &&
            previousCost.Value == truncatedCost &&
            string.Equals(previousCurrency, normalizedCurrency, StringComparison.Ordinal))
        {
            return new ActualCarrierCostUpdateResult(false, false, previousCost, previousCurrency);
        }

        var hadDifferentPrevious = previousCost.HasValue;
        ActualCarrierCostIrr = truncatedCost;
        ActualCarrierCostCurrency = normalizedCurrency;
        ActualCarrierCostRecordedAtUtc = recordedAtUtc;
        UpdatedAtUtc = DateTime.UtcNow;
        return new ActualCarrierCostUpdateResult(true, hadDifferentPrevious, previousCost, previousCurrency);
    }

    public readonly record struct ActualCarrierCostUpdateResult(
        bool Changed,
        bool OverwroteDifferentValue,
        decimal? PreviousCostIrr,
        string? PreviousCurrency);

    public decimal Total => IsAdminFree
        ? 0m
        : Items.Sum(x => x.LineTotalInNoor) - ItemDiscountInNoor - CouponDiscountInNoor + ShippingAmountInNoor;
    public decimal OriginalTotal => Items.Sum(x => x.LineTotalInNoor);

    public bool MatchesPaymentQuote(Guid? reservationId, decimal? expectedTotalInNoor) =>
        (FactsSelection is null || (reservationId.HasValue && expectedTotalInNoor.HasValue)) &&
        (!reservationId.HasValue || ReservationId == reservationId.Value) &&
        (!expectedTotalInNoor.HasValue || Total == expectedTotalInNoor.Value);

    private const decimal MaximumOriginalTotalInNoor = 99999999999999m;

    /// <summary>
    /// هم‌اندازهٔ علت رایگان خرید دوره، چون همین متن روی خرید هر قلم رایگان هم ثبت می‌شود.
    /// </summary>
    public const int AdminFreeReasonMaxLength = 1000;

    private Cart()
    {
    }

    public static Cart Create(Guid id, Guid buyerId, string externalUserId, CartItemInput[] items, string? couponCode, string scopeId, bool useShippingFacts = false) => new()
    {
        Id = id,
        ScopeId = FinancialScope.Require(scopeId),
        ReservationId = id,
        BuyerId = new UserId(buyerId),
        BuyerExternalUserId = externalUserId,
        RequestedItemSignatures = items
            .Select(x => CartItemSignature.Format(x.ExternalId, x.Type, x.Quantity))
            .Order(StringComparer.Ordinal)
            .ToArray(),
        FactsSelection = useShippingFacts ? items.ToArray() : null,
        CouponCode = couponCode?.Trim().ToUpperInvariant(),
        Status = CartStatus.Preparing,
        CreatedAtUtc = DateTime.UtcNow,
        UpdatedAtUtc = DateTime.UtcNow,
        ExpiresAtUtc = useShippingFacts ? FactsExpiration() : DateTime.UtcNow.AddMinutes(30)
    };

    /// <summary>
    /// سبد سفارش دستی ادمین. نشانه‌های ادمین فقط هنگام ساخت ثبت می‌شوند تا تکرار همان شناسهٔ سبد
    /// با حالت متفاوت به سبد موجود نچسبد. سفارش ادمین کوپن نمی‌پذیرد.
    /// </summary>
    public static Cart CreateAdminOrder(
        Guid id,
        Guid buyerId,
        string externalUserId,
        CartItemInput[] items,
        Guid adminUserId,
        string? freeReason,
        string scopeId, bool useShippingFacts = false)
    {
        if (adminUserId == Guid.Empty)
        {
            throw new ArgumentException("Admin user id is required.", nameof(adminUserId));
        }

        if (freeReason is not null &&
            (string.IsNullOrWhiteSpace(freeReason) || freeReason.Trim().Length > AdminFreeReasonMaxLength))
        {
            throw new ArgumentException("Free reason must be non-blank and within the allowed length.", nameof(freeReason));
        }

        var cart = Create(id, buyerId, externalUserId, items, couponCode: null, scopeId, useShippingFacts);
        cart.CreatedByAdminUserId = adminUserId;
        cart.AdminFreeReason = freeReason?.Trim();
        return cart;
    }

    public bool HasSameAdminOrder(Cart other) =>
        CreatedByAdminUserId == other.CreatedByAdminUserId &&
        AdminFreeReason == other.AdminFreeReason;

    public static Cart Create(Guid id, Guid buyerId, string externalUserId, string[] ids, string? couponCode, string scopeId) =>
        Create(id, buyerId, externalUserId, ids.Select(x => new CartItemInput(x, ProductItemType.Course, 1)).ToArray(), couponCode, scopeId);

    public bool Matches(CartItemInput[] items, string? couponCode) =>
        RequestedItemSignatures.SequenceEqual(items
            .Select(x => CartItemSignature.Format(x.ExternalId, x.Type, x.Quantity))
            .Order(StringComparer.Ordinal)) &&
        CouponCode == couponCode?.Trim().ToUpperInvariant();

    public bool Matches(string[] ids, string? couponCode) =>
        RequestedItemSignatures.SequenceEqual(ids.Order(StringComparer.Ordinal)) &&
        CouponCode == couponCode?.Trim().ToUpperInvariant();

    public void SetQuote(
        IReadOnlyList<CartQuoteItem> items,
        decimal shippingAmountInNoor = 0m,
        string? shippingRuleLabel = null,
        ShippingAddress? shippingAddress = null,
        string? shippingOriginId = null,
        string? shippingOriginLabel = null,
        int? shippingOriginCityId = null,
        decimal? packagingAmountInNoor = null,
        decimal? estimatedCarrierCostIrr = null,
        bool requestPostexPackaging = false,
        CartShippingSnapshot? shippingSnapshot = null)
    {
        if (Status != CartStatus.Preparing)
        {
            return;
        }

        if (items.Count != RequestedItemSignatures.Length ||
            items.Sum(x => x.LineTotalInNoor) > MaximumOriginalTotalInNoor ||
            !IsWholeNonNegativeNoor(shippingAmountInNoor) ||
            items.Any(HasInvalidPrice) ||
            items.GroupBy(x => (x.ExternalItemId, x.Type)).Any(g => g.Count() > 1) ||
            items.Any(x => !Enum.IsDefined(x.Type) || !ProductParentRule.IsValid(x.ExternalItemId.Trim(), x.ParentExternalId?.Trim())))
        {
            throw new ArgumentException(nameof(items));
        }

        var signatures = items
            .Select(x => CartItemSignature.Format(x.ExternalItemId, x.Type, x.Quantity))
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!signatures.SequenceEqual(RequestedItemSignatures))
        {
            throw new ArgumentException(nameof(items));
        }

        var hasProduct = items.Any(x => x.Type == ProductItemType.Product);
        var normalizedOriginId = string.IsNullOrWhiteSpace(shippingOriginId) ? null : shippingOriginId.Trim();
        var normalizedOriginLabel = string.IsNullOrWhiteSpace(shippingOriginLabel) ? null : shippingOriginLabel.Trim();
        if (normalizedOriginId is not null && normalizedOriginId.Length > ShippingOriginIdMaxLength)
        {
            throw new ArgumentException(nameof(shippingOriginId));
        }

        if (normalizedOriginLabel is not null && normalizedOriginLabel.Length > ShippingOriginLabelMaxLength)
        {
            throw new ArgumentException(nameof(shippingOriginLabel));
        }

        if (shippingSnapshot is not null)
        {
            if (!hasProduct || normalizedOriginId is null || !shippingSnapshot.IsValidForFreeze())
            {
                throw new ArgumentException(nameof(shippingSnapshot));
            }

            if (packagingAmountInNoor is { } pkg && !IsWholeNonNegativeNoor(pkg))
            {
                throw new ArgumentException(nameof(packagingAmountInNoor));
            }

            if (!IsAdminFree &&
                shippingSnapshot.BaseShippingAmountInNoor + packagingAmountInNoor.GetValueOrDefault() != shippingAmountInNoor)
            {
                throw new ArgumentException("Shipping snapshot components must match shipping amount.", nameof(shippingSnapshot));
            }
        }

        _items.Clear();
        _items.AddRange(items.Select(x => new CartItem(
            x.ExternalItemId.Trim(),
            x.Title,
            x.BasePriceInNoor,
            IsAdminFree ? 0m : x.PriceInNoor,
            x.Type,
            x.ParentExternalId?.Trim(),
            x.Quantity,
            x.ItemDiscountInNoor,
            x.CouponDiscountInNoor,
            x.UnitSupplyCostAmount,
            x.UnitSupplyCostCurrency)
        {
            Parcel = x.Type == ProductItemType.Product && x.Parcel is { IsComplete: true } ? x.Parcel : null
        }));
        ItemDiscountInNoor = items.Sum(x => x.ItemDiscountInNoor);
        CouponDiscountInNoor = items.Sum(x => x.CouponDiscountInNoor);
        ShippingAmountInNoor = IsAdminFree ? 0m : shippingAmountInNoor;
        PackagingAmountInNoor = hasProduct ? (IsAdminFree ? 0m : packagingAmountInNoor) : 0m;
        RequestPostexPackaging = hasProduct && requestPostexPackaging;
        EstimatedCarrierCostIrr = hasProduct ? estimatedCarrierCostIrr : null;
        ShippingRuleLabel = string.IsNullOrWhiteSpace(shippingRuleLabel) ? null : shippingRuleLabel.Trim();
        ShippingAddress = hasProduct ? shippingAddress : null;
        // الزام مبدأ در prepare زنده (CartPricingClient) و ساخت مرسوله است؛ اینجا فقط فریز می‌شود.
        ShippingOriginId = hasProduct ? normalizedOriginId : null;
        ShippingOriginLabel = hasProduct && normalizedOriginId is not null ? normalizedOriginLabel : null;
        ShippingOriginCityId = hasProduct && shippingSnapshot is null ? shippingOriginCityId : null;
        ShippingSnapshot = hasProduct && shippingSnapshot is not null
            ? (IsAdminFree
                ? shippingSnapshot with { BaseShippingAmountInNoor = 0m, Sender = shippingSnapshot.Sender with { } }
                : shippingSnapshot with { Sender = shippingSnapshot.Sender with { } })
            : null;

        if (_items.Sum(x => x.AllocatedAmountInNoor) + ShippingAmountInNoor != Total)
        {
            throw new ArgumentException("Allocations plus shipping must match cart total.");
        }

        SalesSnapshotVersion = CurrentSalesSnapshotVersion;
        Status = CartStatus.Ready;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    private static bool HasInvalidPrice(CartQuoteItem item) =>
        string.IsNullOrWhiteSpace(item.Title) ||
        item.Title.Length > 255 ||
        item.Quantity < 1 ||
        !IsWholeNonNegativeNoor(item.BasePriceInNoor) ||
        !IsWholeNonNegativeNoor(item.ItemDiscountInNoor) ||
        !IsWholeNonNegativeNoor(item.CouponDiscountInNoor) ||
        !IsWholeNonNegativeNoor(item.PriceInNoor) ||
        item.LineTotalInNoor - item.ItemDiscountInNoor - item.CouponDiscountInNoor != item.PriceInNoor;

    private static bool IsWholeNonNegativeNoor(decimal amount) =>
        amount >= 0 && decimal.Truncate(amount) == amount;

    public void AwaitTopUp(Guid id)
    {
        if (Status is not (CartStatus.Ready or CartStatus.AwaitingTopUp))
        {
            throw new InvalidOperationException();
        }
        TopUpRequestId = id;
        Status = CartStatus.AwaitingTopUp;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Reopen()
    {
        if (Status is not (CartStatus.Failed or CartStatus.Expired) || !Synchronized)
        {
            throw new InvalidOperationException();
        }
        TopUpRequestId = null;
        ReservationId = Guid.NewGuid();
        _items.Clear();
        ItemDiscountInNoor = 0;
        CouponDiscountInNoor = 0;
        SalesSnapshotVersion = 0;
        ShippingAmountInNoor = 0;
        PackagingAmountInNoor = null;
        EstimatedCarrierCostIrr = null;
        RequestPostexPackaging = false;
        ShippingRuleLabel = null;
        ShippingOriginId = null;
        ShippingOriginLabel = null;
        ShippingOriginCityId = null;
        ShippingSnapshot = null;
        ShippingAddress = null;
        Status = CartStatus.Preparing;
        Synchronized = false;
        LastSyncErrorCode = null;
        UpdatedAtUtc = DateTime.UtcNow;
        ExpiresAtUtc = FactsSelection is null ? DateTime.UtcNow.AddMinutes(30) : FactsExpiration();
    }

    private static DateTime FactsExpiration()
    {
        var expires = DateTime.UtcNow.AddMinutes(30);
        return new DateTime(expires.Ticks - expires.Ticks % TimeSpan.TicksPerMillisecond, DateTimeKind.Utc);
    }

    internal void MarkPaidForBatch(Guid batchId, Guid reservationId)
    {
        MarkPaid();
        CheckoutBatchId = batchId;
        ReservationId = reservationId;
    }

    public void MarkPaid()
    {
        if (Status is not (CartStatus.Ready or CartStatus.AwaitingTopUp))
        {
            throw new InvalidOperationException();
        }
        Status = CartStatus.Paid;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void Fail(bool expired = false)
    {
        if (Status == CartStatus.Paid)
        {
            return;
        }
        if (expired && (Status is not (CartStatus.Preparing or CartStatus.Ready) || ExpiresAtUtc > DateTime.UtcNow))
        {
            return;
        }
        Status = expired ? CartStatus.Expired : CartStatus.Failed;
        UpdatedAtUtc = DateTime.UtcNow;
    }

    public void RecordSynchronization(bool succeeded, string? errorCode)
    {
        if (Synchronized)
        {
            return;
        }
        SyncAttempts++;
        LastSyncAttemptAtUtc = DateTime.UtcNow;
        UpdatedAtUtc = DateTime.UtcNow;
        Synchronized = succeeded;
        LastSyncErrorCode = succeeded ? null : errorCode;
    }
}
