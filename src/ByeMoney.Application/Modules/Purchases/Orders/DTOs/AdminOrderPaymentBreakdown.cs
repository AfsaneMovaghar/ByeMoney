namespace ByeMoney.Application.Modules.Purchases.Orders.DTOs;

/// <summary>
/// تفکیک دقیق منابع پرداخت یک سفارش پرداخت‌شده فقط برای نمای ادمین.
/// برای سفارش‌های غیرپرداختی، رایگان یا قدیمی بدون سند خرید در دفتر کل null است.
/// </summary>
public sealed record AdminOrderPaymentBreakdown(
    decimal GiftAmountInNoor,
    decimal RegularAmountInNoor,
    bool IsSharedGatewayTopUp,
    decimal? GatewayTopUpAppliedInNoor = null,
    decimal? GatewayTopUpTotalInNoor = null,
    decimal? GatewayTopUpAmountRial = null,
    decimal? PreviousWalletRegularInNoor = null,
    decimal? BatchTotalInNoor = null,
    decimal? BatchGiftInNoor = null,
    decimal? BatchRegularInNoor = null,
    decimal? BatchGatewayTopUpAppliedInNoor = null,
    decimal? BatchGatewayTopUpTotalInNoor = null,
    decimal? BatchGatewayTopUpAmountRial = null,
    decimal? BatchPreviousWalletRegularInNoor = null);
