using ByeMoney.API.Contracts.Geography;
using ByeMoney.API.Resources;
using ByeMoney.Application.Modules.Geography.Constants;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ByeMoney.API.Authentication;

/// <summary>
/// احراز هویت اختصاصی مسیرهای سرویس‌به‌سرویس Strapi با کلید <c>STRAPI_TO_BYEMONEY_SERVICE_KEY</c>.
/// کلید فرانت و کلیدهای مفقود/کوتاه/چندمقداری رد می‌شوند.
/// در صورت یکسان بودن کلید تنظیم‌شدهٔ Strapi و فرانت، دسترسی مسدود می‌ماند.
/// </summary>
public sealed class StrapiServiceKeyFilter(
    IConfiguration configuration,
    ILogger<StrapiServiceKeyFilter> logger) : IAuthorizationFilter
{
    public const string StrapiKeyName = ServiceKeyMatcher.StrapiKeyName;
    public const string FrontendKeyName = ServiceKeyMatcher.FrontendKeyName;

    public void OnAuthorization(AuthorizationFilterContext context)
    {
        var path = context.HttpContext.Request.Path;

        if (!ServiceKeyMatcher.TryGetSingleHeaderValue(context.HttpContext.Request.Headers, out var provided))
        {
            logger.LogWarning(
                "Strapi-only route rejected: missing, empty, or multi-value service key header. Path {Path}",
                path);
            Reject(context);
            return;
        }

        var strapiKey = configuration[StrapiKeyName];
        var frontendKey = configuration[FrontendKeyName];

        if (ServiceKeyMatcher.AreConfiguredKeysEqual(strapiKey, frontendKey))
        {
            logger.LogError(
                "Strapi-only route closed: {StrapiKeyName} and {FrontendKeyName} must not share the same value. Path {Path}",
                StrapiKeyName,
                FrontendKeyName,
                path);
            Reject(context);
            return;
        }

        // مقایسه با هر دو کلید بدون توقف زودهنگام انجام می‌شود.
        var isStrapi = ServiceKeyMatcher.Matches(provided, strapiKey);
        var isFrontend = ServiceKeyMatcher.Matches(provided, frontendKey);

        if (!isStrapi || isFrontend)
        {
            logger.LogWarning(
                "Strapi-only route rejected: invalid service key. Path {Path}",
                path);
            Reject(context);
            return;
        }

        logger.LogInformation("Strapi-only route authorized. Path {Path}", path);
    }

    private static void Reject(AuthorizationFilterContext context)
    {
        context.Result = new UnauthorizedObjectResult(new GeographyErrorResponse(
            GeographyReadErrorCodes.ServiceUnauthorized,
            ApiErrors.Middleware_UnauthorizedTitle));
    }
}
