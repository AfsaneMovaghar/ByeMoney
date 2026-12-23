using System.Net;
using ByeMoney.Application.Modules.Geography.DTOs;
using ByeMoney.Application.Modules.Geography.Interfaces;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Infrastructure.Modules.PostexIntegration.Clients;

/// <summary>
/// دریافت کامل فهرست استان‌ها و شهرها از پستکس با استفاده از <c>HttpClient</c> نام‌دار <c>Postex</c>.
/// کلید دسترسی، هدرها و بدنهٔ خام خطا هیچ‌گاه لاگ نمی‌شوند.
/// </summary>
public sealed class PostexLocalityClient(
    HttpClient http,
    PostexOptions options,
    ILogger<PostexLocalityClient> logger) : IPostexLocalityClient
{
    public const string LocalitiesEndpointPath = "api/v1/locality/cities/all";

    public bool IsConfigured => options.Enabled && !string.IsNullOrWhiteSpace(options.ApiKey);

    public async Task<PostexLocalityFetchResult> FetchAllLocalitiesAsync(CancellationToken ct)
    {
        if (!IsConfigured)
        {
            return new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.NotConfigured,
                null,
                null,
                []);
        }

        try
        {
            using var response = await http.GetAsync(LocalitiesEndpointPath, ct);
            var statusCode = (int)response.StatusCode;

            if (response.StatusCode != HttpStatusCode.OK)
            {
                logger.LogWarning(
                    "Postex localities request returned unexpected HTTP status {StatusCode}.",
                    statusCode);

                return new PostexLocalityFetchResult(
                    PostexLocalityFetchOutcome.Failed,
                    null,
                    statusCode,
                    []);
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            var parsed = PostexLocalityParser.Parse(body, statusCode);
            if (parsed.Outcome != PostexLocalityFetchOutcome.Succeeded)
            {
                logger.LogWarning(
                    "Postex localities payload validation failed with {IssueCount} issue(s) (HTTP {StatusCode}).",
                    parsed.Issues.Count,
                    statusCode);
            }

            return parsed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            logger.LogWarning("Postex localities request timed out.");
            return new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Timeout,
                null,
                null,
                []);
        }
        catch (HttpRequestException)
        {
            logger.LogWarning("Postex localities request failed due to a network error.");
            return new PostexLocalityFetchResult(
                PostexLocalityFetchOutcome.Failed,
                null,
                null,
                []);
        }
    }
}
