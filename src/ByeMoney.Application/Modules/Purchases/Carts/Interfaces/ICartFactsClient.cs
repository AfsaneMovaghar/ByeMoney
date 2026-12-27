using ByeMoney.Application.Modules.Purchases.Carts.DTOs;
using ByeMoney.Domain.Common.Generic;

namespace ByeMoney.Application.Modules.Purchases.Carts.Interfaces;

/// <summary>
/// کلاینت قرارداد I19 برای دریافت اطلاعات خام سبد خرید (بدون محاسبهٔ ارسال) از Strapi.
/// </summary>
public interface ICartFactsClient
{
    Task<Result<CartFactsPreviewResponse>> PreviewAsync(
        CartFactsPreviewRequest request,
        CancellationToken ct);

    Task<Result<CartFactsPrepareResponse>> PrepareSingleAsync(
        CartFactsPrepareRequest request,
        CancellationToken ct);

    Task<Result<BatchCartFactsPrepareResponse>> PrepareBatchAsync(
        BatchCartFactsPrepareRequest request,
        CancellationToken ct);
}
