namespace ByeMoney.Application.Modules.TarhElahiIntegration.DTOs;

public sealed class TarhElahiUserNotificationDto
{
    public string ExternalUserId { get; init; } = string.Empty;
    public string Type { get; init; } = string.Empty;
    public string Title { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
    public string? Hint { get; init; }
    public string Link { get; init; } = string.Empty;
    public string RawId { get; init; } = string.Empty;
    public string EventKey { get; init; } = string.Empty;
    public TarhElahiSmsDto? Sms { get; init; }
}

public sealed class TarhElahiSmsDto
{
    public string Kind { get; init; } = string.Empty;
    public decimal? AmountNoor { get; init; }
}
