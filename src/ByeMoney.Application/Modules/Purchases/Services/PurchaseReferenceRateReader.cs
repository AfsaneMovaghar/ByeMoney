using ByeMoney.Application.Modules.Settings.Interfaces;
using ByeMoney.Domain.Modules.Settings;

namespace ByeMoney.Application.Modules.Purchases.Services;

public static class PurchaseReferenceRateReader
{
    public static async Task<decimal?> ReadAsync(
        ISystemSettingRepository settings,
        CancellationToken cancellationToken)
    {
        var value = await settings.GetValueByKeyAsync(SystemSettingConstants.Keys.RialToNoor, cancellationToken);
        return RialToNoorRate.TryParse(value, out var rate) ? rate : null;
    }
}
