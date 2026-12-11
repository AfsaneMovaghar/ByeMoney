using System.Net.Http.Json;
using ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;
using ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;
using Microsoft.Extensions.Logging;

namespace ByeMoney.Infrastructure.Modules.TarhElahiIntegration.Clients;

public sealed class TarhElahiNotificationClient(
    HttpClient httpClient,
    ILogger<TarhElahiNotificationClient> logger) : ITarhElahiNotificationClient
{
    private const string Endpoint = "api/integrations/byemoney/v1/notifications";

    public async Task<bool> SendNotificationAsync(TarhElahiUserNotificationDto payload, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payload);

        if (httpClient.BaseAddress is null)
        {
            logger.LogDebug("TarhElahi notification skipped because BaseAddress is not configured.");
            return false;
        }

        try
        {
            using var response = await httpClient.PostAsJsonAsync(Endpoint, payload, ct);
            if (response.IsSuccessStatusCode)
            {
                return true;
            }

            logger.LogWarning(
                "TarhElahi notification endpoint returned status {StatusCode} for event {EventKey}.",
                (int)response.StatusCode,
                payload.EventKey);
            return false;
        }
        catch (OperationCanceledException ex) when (ct.IsCancellationRequested)
        {
            logger.LogDebug(
                ex,
                "TarhElahi notification canceled by caller for event {EventKey}.",
                payload.EventKey);
            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(
                ex,
                "Failed to send TarhElahi notification for event {EventKey}.",
                payload.EventKey);
            return false;
        }
    }
}
