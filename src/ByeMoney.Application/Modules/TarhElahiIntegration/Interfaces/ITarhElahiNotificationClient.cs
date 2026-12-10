using ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;

namespace ByeMoney.Application.Modules.TarhElahiIntegration.Interfaces;

public interface ITarhElahiNotificationClient
{
    Task<bool> SendNotificationAsync(TarhElahiUserNotificationDto payload, CancellationToken ct = default);
}
