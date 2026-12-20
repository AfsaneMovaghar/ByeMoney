using ByeMoney.Application.Modules.Purchases.ShippingOrigins.DTOs;

namespace ByeMoney.Application.Modules.Purchases.ShippingOrigins.Interfaces;

public interface IPostexLegacyOriginReader
{
    IReadOnlyDictionary<string, LegacyPostexSenderData> ReadConfiguredOrigins();
}
