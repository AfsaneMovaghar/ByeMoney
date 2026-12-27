namespace ByeMoney.Application.Modules.Purchases.Carts.Constants;

public static class CartErrorCodes
{
    public const string Invalid = "CART_INVALID";
    public const string Conflict = "CART_CONFLICT";
    public const string BatchConflict = "BATCH_CONFLICT";
    public const string ActiveCheckout = "ACTIVE_CHECKOUT";
    public const string BatchReplaced = "BATCH_REPLACED";
    public const string BatchUnavailable = "BATCH_UNAVAILABLE";
    public const string RouteChanged = "ROUTE_CHANGED";
    public const string NotFound = "CART_NOT_FOUND";
    public const string InsufficientBalance = "CART_INSUFFICIENT_BALANCE";
    public const string Unavailable = "CART_UNAVAILABLE";
    public const string StockUnavailable = "CART_STOCK_UNAVAILABLE";
    public const string UserInactive = "CART_USER_INACTIVE";
    public const string StaleQuote = "CART_STALE_QUOTE";
    public const string ServiceUnauthorized = "SERVICE_UNAUTHORIZED";
}
