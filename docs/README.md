# راهنمای مستندات بای‌مانی

هر موضوع یک مرجع دارد. گزارش آزمون، پلن کار تمام‌شده و فهرست تغییرات سند نیستند؛ تاریخچه در Git است.

## وضعیت محیط‌ها (تأیید مالک، ۲۰۲۶-۱۲-۲۴)

| سیستم | وضعیت |
|---|---|
| فرانت طرح الهی (Next.js) | روی سرور. شاخهٔ `ByeMoney` با `master` یکی است |
| بک طرح الهی (Strapi) | روی سرور. شاخهٔ `byeMoney` با `master` یکی است |
| بای‌مانی (.NET 10 + PostgreSQL) | مستقر روی Production |

طبق اعلام مالک، استقرار اولیه و عملیات پس از استقرار هر سه سرویس انجام شده‌اند. تگ `prod-2026-12-14` در هر سه مخزن موجود است. نسخهٔ دقیق جاری Production باید از محیط مقصد مشخص شود.

## مرجع هر موضوع

| موضوع | مرجع |
|---|---|
| قواعد کسب‌وکار، مالکیت، معماری، مالی | [تصمیم‌ها](architecture/ByeMoney-Decisions.md) — D11 نقشهٔ راه، D12 معیار عرضه |
| API، DTO، هویت و رفتار اتصال | [قرارداد اتصال](integration/ByeMoney-Strapi-Integration.md) |
| مجوزها و نقش‌ها | [ماتریس دسترسی](architecture/Permissions-Matrix.md) |
| کارهای باز | [TASKS](../TASKS.md) و [پلن تحلیل](planning/TASK-PLANS.md) |
| باگ سایت روی سرور | [HOTFIXES](../HOTFIXES.md) |
| قواعد کار ایجنت | [AGENTS](../AGENTS.md) |
| نقطهٔ شروع کد فرانت | [راهنمای فنی](../../front-end/docs/Technical-Guide.md) و [ساخت صفحهٔ ادمین](../../front-end/docs/ADMIN_UI_GUIDE.md) |

ردیف انجام‌شده از `TASKS.md` و `HOTFIXES.md` حذف می‌شود. اگر رفتار کد عوض شد، بند تصمیم یا قرارداد همان رفتار به‌روز می‌شود.

## اجرای محلی بای‌مانی

پیش‌نیاز: .NET 10 و PostgreSQL. اتصال، JWT و کلیدهای سرویس در env هستند و در سند یا Git نمی‌آیند.

```powershell
dotnet build ByeMoney.sln
dotnet run --project src/ByeMoney.API -- --environment Development
dotnet test src/ByeMoney.UnitTests/ByeMoney.UnitTests.csproj
```

آزمون PostgreSQL با `BYEMONEY_CART_PG_TESTS=1` و `BYEMONEY_TEST_CONNECTION_STRING` روشن می‌شود. اجرا نشدن این آزمون، قبولی نیست.
