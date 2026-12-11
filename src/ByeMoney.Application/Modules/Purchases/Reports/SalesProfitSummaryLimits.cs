namespace ByeMoney.Application.Modules.Purchases.Reports;

public static class SalesProfitSummaryLimits
{
    /// <summary>
    /// یک سال شمسی کبیسه با انتهای همان روز در تهران از ۳۷۰ روز کمتر است.
    /// این سقف بازهٔ «امسال» را جا می‌دهد و اسکن چندساله را رد می‌کند.
    /// </summary>
    public const int MaxRangeDays = 370;
}
