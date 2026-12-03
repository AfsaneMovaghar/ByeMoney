using ByeMoney.Application.Modules.Purchases.Carts.Constants;
using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

/// <summary>
/// تعارض سبد که از سرویس قیمت‌گذاری دلیل متمایز (<c>reason</c>) دارد و باید به کلاینت منتقل شود.
/// </summary>
public interface ICartConflictReasonFailure
{
    string? Reason { get; }
}

/// <summary>
/// تعارض سبد برای یک قلم مشخص که کمبود موجودی نیست. کد <c>CART_CONFLICT</c> و پیام فارسی قلم حفظ می‌شود.
/// </summary>
public interface ICartConflictLineFailure
{
    CartLineError LineError { get; }
}

public sealed class CartConflictReasonFailure<T> : Result<T>, ICartConflictReasonFailure
{
    private CartConflictReasonFailure(string message, string reason)
        : base(false, default, message, ResultStatus.Conflict, CartErrorCodes.Conflict)
    {
        Reason = reason;
    }

    public string? Reason { get; }

    public static CartConflictReasonFailure<T> Create(string message, string reason) =>
        new(message, reason);
}

public sealed class CartConflictLineFailure<T> : Result<T>, ICartConflictLineFailure, ICartConflictReasonFailure
{
    private CartConflictLineFailure(string message, CartLineError lineError, string? reason)
        : base(false, default, message, ResultStatus.Conflict, CartErrorCodes.Conflict)
    {
        LineError = lineError;
        Reason = reason;
    }

    public CartLineError LineError { get; }
    public string? Reason { get; }

    public static CartConflictLineFailure<T> Create(string message, CartLineError lineError, string? reason = null) =>
        new(message, lineError, reason);
}

public static class CartFailureCopy
{
    public static Result<T> Copy<T>(Result result)
    {
        if (result is ICartStockFailure stockFailure)
        {
            return CartStockFailure<T>.Create(stockFailure.LineError);
        }

        if (result is ICartConflictLineFailure parcelFailure)
        {
            var reason = (result as ICartConflictReasonFailure)?.Reason;
            return CartConflictLineFailure<T>.Create(result.ErrorMessage!, parcelFailure.LineError, reason);
        }

        if (result is ICartConflictReasonFailure reasonFailure && !string.IsNullOrWhiteSpace(reasonFailure.Reason))
        {
            return CartConflictReasonFailure<T>.Create(result.ErrorMessage!, reasonFailure.Reason);
        }

        return result.Status switch
        {
            ResultStatus.NotFound => Result<T>.NotFound(result.ErrorMessage, result.ErrorCode),
            ResultStatus.Conflict => Result<T>.Conflict(result.ErrorMessage!, result.ErrorCode),
            _ => Result<T>.Failure(result.ErrorMessage!, result.ErrorCode)
        };
    }
}
