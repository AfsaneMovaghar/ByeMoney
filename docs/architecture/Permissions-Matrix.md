# ماتریس دسترسی و مجوزهای ByeMoney (Permission Matrix)

> [!IMPORTANT]
> این سند بر اساس بازتاب (Reflection) مستقیم کدهای واقعی پروژه، کنترلرها و `Permissions.cs` تولید شده است و منعکس‌کننده دقیق وضعیت واقعی اندپوینت‌ها و پالیسی‌ها است.

## ۱. فهرست مجوزهای تعریف‌شده در سامانه (Permissions)

| کد پرمیژن (Domain) | شناسه پالیسی در API (Policy) | توضیح و حوزه عملکرد |
| :--- | :--- | :--- |
| `Noor.Inject` | `RequireNoorInject` | مجوز لغو خرید کالای فیزیکی و برگشت نور و موجودی (پیش‌نمایش، لغو و رسیدگی به restock)؛ endpoint تزریق مستقیم نور ندارد |
| `Noor.Gift` | `RequireNoorGift` | مجوز ثبت هدیهٔ نور (نور هدیه از مسیر خروج قابل برداشت نیست) |
| `Noor.Withdraw` | `RequireNoorWithdraw` | مجوز خروج نور و ثبت وجه ریالی پرداخت‌شده (جدا از `Noor.Inject`) |
| `TopUp.Review` | `RequireTopUpReview` | مجوز تأیید یا رد شارژ، ثبت شارژ به‌نیابت کاربر (کارت‌به‌کارت مستقیم Confirmed، رسید اختیاری)، جست‌وجوی شارژ با کد مرجع و بازبینی پرونده‌های درگاه؛ هم تأیید و هم ساخت اعتبار را پوشش می‌دهد |
| `Courses.Manage` | `RequireCoursesManage` | مجوز ثبت و مدیریت خرید دوره به‌نیابت از کاربر |
| `Wallet.View` | `RequireWalletView` | مجوز استعلام دسته‌جمعی مانده کیف‌پول‌ها |
| `Purchases.View` | `RequirePurchasesView` | مجوز خواندن فهرست خریدهای دوره |
| `Purchases.Settle` | `RequirePurchasesSettle` | مجوز بستن دورهٔ تسویهٔ سفارش‌های بای‌مانی (تگ گزارشی، بدون Ledger) |

## ۲. ماتریس احراز هویت و دسترسی اندپوینت‌ها (Endpoint Authorization Matrix)

سطح دسترسی جدول فقط وضعیت JWT و Policy را نشان می‌دهد. مسیرهای GatewayTopUp با وجود برچسب Anonymous، با کلید سرویس و فیلتر اختصاصی محافظت می‌شوند.

| ماژول / کنترلر | متد | مسیر (Route) | سطح دسترسی / پالیسی | پرمیژن مورد نیاز |
| :--- | :--- | :--- | :--- | :--- |
| AdminAssistedTopUp | `POST` | `/api/admin/topups/assisted` | نیازمند پالیسی `RequireTopUpReview` | `TopUp.Review` |
| AdminCartOrders | `POST` | `/api/admin/carts/{cartId:guid}/shipments/confirm-postex-refund` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminCartOrders | `POST` | `/api/admin/carts/orders` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminCartOrders | `POST` | `/api/admin/carts/{cartId:guid}/shipments` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminCartOrders | `PUT` | `/api/admin/carts/{cartId:guid}/manual-carrier-cost` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminCartOrders | `POST` | `/api/admin/carts/{cartId:guid}/shipments/reset-postex` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminFinancialReports | `GET` | `/api/admin/reports/physical-order-margins` | نیازمند پالیسی `RequireFinancialReportsView` | `Reports.Financial.View` |
| AdminFinancialReports | `GET` | `/api/admin/reports/product-sales-lines` | نیازمند پالیسی `RequireFinancialReportsView` | `Reports.Financial.View` |
| AdminFinancialReports | `GET` | `/api/admin/reports/sales-profit-summary` | نیازمند پالیسی `RequireFinancialReportsView` | `Reports.Financial.View` |
| AdminGatewayReview | `GET` | `/api/admin/topups/gateway-reviews/{clientReferenceCode}` | نیازمند پالیسی `RequireTopUpReview` | `TopUp.Review` |
| AdminGatewayReview | `POST` | `/api/admin/topups/gateway-reviews/resolve` | نیازمند پالیسی `RequireTopUpReview` | `TopUp.Review` |
| AdminGeography | `GET` | `/api/admin/geography/provinces/{provinceId}/cities` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminGeography | `GET` | `/api/admin/geography/provinces` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminGeography | `POST` | `/api/admin/geography/sync` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminGift | `POST` | `/api/admin/noor-gifts` | نیازمند پالیسی `RequireNoorGift` | `Noor.Gift` |
| AdminLedger | `GET` | `/api/admin/ledger/transactions` | نیازمند پالیسی `RequireWalletView` | `Wallet.View` |
| AdminNoorWithdrawals | `POST` | `/api/admin/noor-withdrawals` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminNoorWithdrawals | `GET` | `/api/admin/noor-withdrawals/{withdrawalId:guid}` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminNoorWithdrawals | `GET` | `/api/admin/noor-withdrawals` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminNoorWithdrawals | `POST` | `/api/admin/noor-withdrawals/{withdrawalId:guid}/payment` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminNoorWithdrawals | `GET` | `/api/admin/noor-withdrawals/{withdrawalId:guid}/receipt` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminNoorWithdrawals | `GET` | `/api/admin/noor-withdrawals/refundable-topups` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminNoorWithdrawals | `POST` | `/api/admin/noor-withdrawals/{withdrawalId:guid}/reverse` | نیازمند پالیسی `RequireNoorWithdraw` | `Noor.Withdraw` |
| AdminOrders | `GET` | `/api/admin/orders/access-scope` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrders | `GET` | `/api/admin/orders/counts` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrders | `GET` | `/api/admin/orders/{orderId}` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrders | `GET` | `/api/admin/orders` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrders | `GET` | `/api/admin/orders/{orderId}/receipt` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrderSettlements | `POST` | `/api/admin/order-settlements` | نیازمند پالیسی `RequirePurchasesSettle` | `Purchases.Settle` |
| AdminOrderSettlements | `GET` | `/api/admin/order-settlements` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrderSettlements | `GET` | `/api/admin/order-settlements/{periodId:guid}/orders` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminOrderSettlements | `GET` | `/api/admin/order-settlements/preview` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminPhysicalCancellations | `POST` | `/api/admin/physical-purchases/{purchaseId:guid}/cancel` | نیازمند پالیسی `RequireNoorInject` | `Noor.Inject` |
| AdminPhysicalCancellations | `GET` | `/api/admin/physical-purchases/pending-restocks` | نیازمند پالیسی `RequireNoorInject` | `Noor.Inject` |
| AdminPhysicalCancellations | `GET` | `/api/admin/physical-purchases/{purchaseId:guid}/cancellation-preview` | نیازمند پالیسی `RequireNoorInject` | `Noor.Inject` |
| AdminPhysicalCancellations | `POST` | `/api/admin/physical-purchases/{purchaseId:guid}/closed-parcel-refund` | نیازمند پالیسی `RequireNoorInject` | `Noor.Inject` |
| AdminPhysicalCancellations | `POST` | `/api/admin/physical-purchases/restocks/{operationId:guid}/resolve` | نیازمند پالیسی `RequireNoorInject` | `Noor.Inject` |
| AdminPhysicalCancellations | `POST` | `/api/admin/physical-purchases/restocks/{operationId:guid}/retry` | نیازمند پالیسی `RequireNoorInject` | `Noor.Inject` |
| AdminPhysicalPurchases | `POST` | `/api/admin/physical-purchases/{purchaseId:guid}/shipments/refresh` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminPhysicalPurchases | `POST` | `/api/admin/physical-purchases/{purchaseId:guid}/carrier-alert/resolve` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminPhysicalPurchases | `POST` | `/api/admin/physical-purchases/{purchaseId:guid}/carrier-return/resolve` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminPhysicalPurchases | `PUT` | `/api/admin/physical-purchases/{purchaseId:guid}/delivery-status` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminPurchases | `GET` | `/api/admin/purchases` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminPurchases | `GET` | `/api/admin/purchases/{purchaseId:guid}` | نیازمند پالیسی `RequirePurchasesView` | `Purchases.View` |
| AdminShippingOrigins | `POST` | `/api/admin/shipping-origins` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `GET` | `/api/admin/shipping-origins/{originId}` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `GET` | `/api/admin/shipping-origins/{originId}/settings` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `POST` | `/api/admin/shipping-origins/import` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `POST` | `/api/admin/shipping-origins/settings/import` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `GET` | `/api/admin/shipping-origins` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `PUT` | `/api/admin/shipping-origins/{originId}/status` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `PUT` | `/api/admin/shipping-origins/{originId}` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `PUT` | `/api/admin/shipping-origins/{originId}/sender-profile` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingOrigins | `PUT` | `/api/admin/shipping-origins/{originId}/settings` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegionOperators | `POST` | `/api/admin/shipping-regions/{regionId:guid}/operators` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegionOperators | `GET` | `/api/admin/shipping-regions/operator-candidates` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegionOperators | `GET` | `/api/admin/shipping-regions/{regionId:guid}/operators` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegionOperators | `DELETE` | `/api/admin/shipping-regions/{regionId:guid}/operators/{userId:guid}` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegions | `POST` | `/api/admin/shipping-regions` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegions | `GET` | `/api/admin/shipping-regions/{regionId:guid}` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegions | `GET` | `/api/admin/shipping-regions` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminShippingRegions | `PUT` | `/api/admin/shipping-regions/{regionId:guid}` | نیازمند پالیسی `RequireCoursesManage` | `Courses.Manage` |
| AdminTopUp | `POST` | `/api/admin/topups/{id:guid}/confirm` | نیازمند پالیسی `RequireTopUpReview` | `TopUp.Review` |
| AdminTopUp | `GET` | `/api/admin/topups/permissions` | احراز هویت شده (JWT) | — |
| AdminTopUp | `POST` | `/api/admin/topups/{id:guid}/reject` | نیازمند پالیسی `RequireTopUpReview` | `TopUp.Review` |
| AdminWallet | `POST` | `/api/admin/wallets/batch-balances` | نیازمند پالیسی `RequireWalletView` | `Wallet.View` |
| Auth | `POST` | `/api/auth/sync` | احراز هویت شده (JWT) | — |
| Carts | `POST` | `/api/carts/{cartId:guid}/cancel` | احراز هویت شده (JWT) | — |
| Carts | `GET` | `/api/carts/{cartId:guid}` | احراز هویت شده (JWT) | — |
| Carts | `GET` | `/api/carts/active` | احراز هویت شده (JWT) | — |
| Carts | `POST` | `/api/carts/checkout` | احراز هویت شده (JWT) | — |
| Carts | `POST` | `/api/carts/{cartId:guid}/purchase` | احراز هویت شده (JWT) | — |
| Carts | `POST` | `/api/carts/{cartId:guid}/topup` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `GET` | `/api/checkout-batches/active` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `GET` | `/api/checkout-batches/by-topup/{id:guid}` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `POST` | `/api/checkout-batches/{id:guid}/cancel` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `POST` | `/api/checkout-batches/checkout` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `GET` | `/api/checkout-batches/{id:guid}` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `POST` | `/api/checkout-batches/{id:guid}/pay` | احراز هویت شده (JWT) | — |
| CheckoutBatches | `POST` | `/api/checkout-batches/preview` | احراز هویت شده (JWT) | — |
| Courses | `GET` | `/api/courses/{externalCourseId}/checkout` | احراز هویت شده (JWT) | — |
| Courses | `POST` | `/api/courses/purchase` | احراز هویت شده (JWT) | — |
| GatewayTopUp | `GET` | `/api/integrations/topups/by-reference/{clientReferenceCode}/confirmation` | عمومی (Anonymous) | — |
| GatewayTopUp | `GET` | `/api/integrations/topups/v1/gateway-reviews/{clientReferenceCode}` | عمومی (Anonymous) | — |
| GatewayTopUp | `POST` | `/api/integrations/topups/v1/gateway-reviews/open` | عمومی (Anonymous) | — |
| GatewayTopUp | `POST` | `/api/integrations/topups/gateway-results` | عمومی (Anonymous) | — |
| GatewayTopUp | `POST` | `/api/integrations/topups/v1/gateway-reviews/reopen` | عمومی (Anonymous) | — |
| GeographyIntegration | `GET` | `/api/integrations/geography/v1/dataset` | عمومی (Anonymous) | — |
| MyOrders | `POST` | `/api/me/orders/{orderId}/confirm-delivery` | احراز هویت شده (JWT) | — |
| MyOrders | `GET` | `/api/me/orders/{orderId}` | احراز هویت شده (JWT) | — |
| MyOrders | `GET` | `/api/me/orders` | احراز هویت شده (JWT) | — |
| MyOrders | `GET` | `/api/me/orders/{orderId}/receipt` | احراز هویت شده (JWT) | — |
| MyPhysicalOrders | `POST` | `/api/me/physical-orders/{cartId:guid}/cancel` | احراز هویت شده (JWT) | — |
| MyPhysicalOrders | `GET` | `/api/me/physical-orders/{cartId:guid}/cancellation-preview` | احراز هویت شده (JWT) | — |
| MyPurchases | `GET` | `/api/purchases` | احراز هویت شده (JWT) | — |
| MyPurchases | `GET` | `/api/purchases/{purchaseId:guid}` | احراز هویت شده (JWT) | — |
| Settings | `GET` | `/api/settings/conversion-rate` | عمومی (Public / بدون Authorize) | — |
| ShippingOrigins | `GET` | `/api/shipping-origins` | عمومی (Anonymous) | — |
| TopUp | `POST` | `/api/topup/requests` | احراز هویت شده (JWT) | — |
| TopUp | `GET` | `/api/topup/{topUpId:guid}/checkout` | احراز هویت شده (JWT) | — |
| TopUpReceipt | `GET` | `/api/topup/requests/{topUpId:guid}/receipt` | احراز هویت شده (JWT) | — |
| Wallet | `GET` | `/api/wallet/balance` | احراز هویت شده (JWT) | — |
| Wallet | `GET` | `/api/wallet/transactions` | احراز هویت شده (JWT) | — |

## ۳. اصول معماری و قواعد RBAC در ByeMoney

1. **جداسازی Role از Endpoint:** هیچ کنترلر یا اکشنی نباید مستقیماً از `[Authorize(Roles = ...)]` استفاده کند. تمام کنترلرها باید منحصراً بر پایه Policy / Permission باشند.
2. **نقش‌ها به عنوان کانتینر پرمیژن:** نقش `Admin` صرفاً مجموعه‌ای از این پرمیژن‌ها در پایگاه داده است و از طریق `RbacClaimsTransformation` به Claimهای کاربر تبدیل می‌شود.
3. **تغییرناپذیری نام‌های دیتابیس بدون Migration:** کدهای پرمیژن موجود در دیتابیس (`Noor.Inject` و `TopUp.Review`) همواره با داده‌های Seed و جداول `Permissions` و `RolePermissions` هماهنگ هستند.
