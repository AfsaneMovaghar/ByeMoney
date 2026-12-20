using ByeMoney.Domain.Common;
using ByeMoney.Domain.Common.Generic;
using Microsoft.AspNetCore.Mvc;

namespace ByeMoney.API.Contracts.ShippingOrigins;

public static class ShippingOriginHttpResults
{
    public static IActionResult From<T>(Result<T> result, int successStatusCode = StatusCodes.Status200OK)
    {
        if (result.IsSuccess)
        {
            return new ObjectResult(result.Value)
            {
                StatusCode = successStatusCode
            };
        }

        var error = new ShippingOriginErrorResponse(
            result.ErrorCode ?? "SHIPPING_ORIGIN_ERROR",
            result.ErrorMessage ?? string.Empty);

        return result.Status switch
        {
            ResultStatus.NotFound => new NotFoundObjectResult(error),
            ResultStatus.Conflict => new ConflictObjectResult(error),
            ResultStatus.Forbidden => new ObjectResult(error) { StatusCode = StatusCodes.Status403Forbidden },
            _ => new BadRequestObjectResult(error)
        };
    }
}
