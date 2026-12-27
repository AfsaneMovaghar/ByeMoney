using ByeMoney.Application.Modules.Purchases.Carts.Services;
using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;

namespace ByeMoney.Application.Modules.Purchases.Carts.Services;

/// <summary>
/// خطای ساختاریافتهٔ مسیر پیش‌نمایش و رزرو گروهی قرارداد I19 با حفظ جزئیات <see cref="BatchError"/>.
/// </summary>
public interface ICartFactsBatchFailure
{
    BatchError Error { get; }
}

public sealed class CartFactsBatchFailure<T> : Result<T>, ICartFactsBatchFailure
{
    private CartFactsBatchFailure(BatchError error, ResultStatus status)
        : base(false, default, error.Error, status, error.Code)
    {
        Error = error;
    }

    public BatchError Error { get; }

    public static CartFactsBatchFailure<T> Create(BatchError error, ResultStatus status) =>
        new(error, status);
}
