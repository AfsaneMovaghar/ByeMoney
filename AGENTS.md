# ByeMoney — Agent Guide

## Purpose and language

ByeMoney is a modular-monolith digital wallet. Use Persian for explanations, plans, comments, and user-facing text; use English for code, identifiers, and commit messages.
## نقطهٔ ورود اسناد

- نقشهٔ اسناد و وضعیت محیط‌ها: `docs/README.md`. اعداد و قواعد در سند تصمیم‌ها هستند.
- برای هر تسک: همین قواعد + `TASKS.md`، سپس فقط بند D یا I مربوط. خواندن کامل سند تصمیم‌ها یا قرارداد اتصال برای هر تغییر لازم نیست.

Prefer the smallest change that fully satisfies the requested work. Do not add speculative functionality or infrastructure. When a proposal is justified only by a possible future need, record it as deferred and implement only what the current task requires.

## رویکرد اصلی: تحویل فاز اول (الزامی، بالاتر از سایر بخش‌ها)

هدف فعلی پروژه تحویل فاز اول است. هر تحلیل، کدنویسی و بازبینی باید با این رویکرد انجام شود:

- **فقط آنچه فاز اول لازم دارد:** تغییر را در حد نیاز فاز اول نگه دار. بهبودهای غیرضروری، تعمیم‌های آینده‌نگرانه و زیرساخت اضافه (Over-engineering) اجرا نشود؛ در بخش «یادداشت‌های خارج از اسکوپ» `TASKS.md` ثبت شود تا بعد از فاز اول انجام شود.
- **اولویت باگ‌ها بر پایهٔ وقوع واقعی:** برای هر باگ یا ریسک، پیش از اصلاح دو پرسش را پاسخ بده: (۱) آیا در جریان معمول محیط اجرا واقعاً رخ می‌دهد، یا فقط در سناریوی نظری و غیرواقعی؟ (۲) با چه احتمالی و با چه پیامدی (مالی، امنیتی، از دست رفتن داده، یا صرفاً ظاهری)؟
- **ترتیب اجرا:** اول باگ‌هایی که محتمل‌اند و پیامد مالی، امنیتی یا مسدودکنندهٔ کاربر دارند؛ سپس باگ‌های کم‌احتمال با پیامد جدی؛ باگ‌های نظری یا کم‌اثر مؤجل می‌شوند.
- **ثبت صادقانه:** باگی که وقوع واقعی‌اش اثبات نشده، با برچسب «تأییدنشده» و همراه شاهد کد ثبت شود، نه به‌عنوان باگ قطعی. موردی که اصلاحش پرهزینه‌تر از احتمال وقوعش است، با ذکر دلیل مؤجل شود.
- **اصلاح حداقلی:** کوچک‌ترین تغییری که مشکل واقعی را برطرف کند؛ بازسازی گسترده یا تغییر ساختار فقط وقتی که خودِ باگ واقعی آن را اقتضا کند.
- **راه‌حل درست، نه میان‌بر و نه پیچیده:** «حداقلی» یعنی بدون زیرساخت و تعمیم اضافه، نه ارزان‌ترین راه. برای سادگی و کم‌هزینه‌بودن، کیفیت و روش اصولی فدا نشود. راه‌حل پیشنهادی باید ریشهٔ مشکل را اصولی حل کند. دور زدن مشکل با حذف داده، ضعیف‌کردن آزمون یا خاموش‌کردن قید، ممنوع است. اگر راه اصولی هزینه یا ریسک بیشتری دارد، همان را با دلیل پیشنهاد بده و کاربر تصمیم بگیرد؛ راه ارزان‌تر را فقط به‌عنوان گزینهٔ جایگزین، با ذکر ضعفش، بیاور. اگر بین این دو مردد بودی، خودت انتخاب نکن و پیش از اجرا از کاربر بپرس.

## Communication with the user (الزامی)

- خروجی اجرایی کوتاه باشد: چند خط خلاصهٔ روند، اجرا و نتیجهٔ تحلیل، بدون کد. خروجی طولانی کاربر را گیج می‌کند.
- پلن و تحلیل به‌صورت «کدام روش را انتخاب کرده‌ام و چرا» نوشته شود، نه «کدام خط یا فایل را تغییر می‌دهم». ارجاع به شناسهٔ بندهای اسناد یا شمارهٔ خط فقط به درخواست کاربر.
- کد تغییریافته در پاسخ نهایی بازتولید نشود مگر ضروری یا به درخواست کاربر؛ کاربر کدها را در فایل‌ها می‌بیند.
- هر تسکی که حین کار دیده شد و خارج از دامنهٔ تسک جاری است، در بخش «یادداشت‌های خارج از اسکوپ» فایل `TASKS.md` ثبت شود و اجرا نشود. استثنا: مورد کوتاه و کم‌حجم (چند خط، بدون اثر مالی/معماری/API و بدون مهاجرت) همان لحظه انجام شود و نیازی به ثبت نیست.

## Architecture

- Keep the Application layer independent from Infrastructure.
- Each layer owns its `DependencyInjection.cs`; `Program.cs` only composes them.
- Add packages only to the layer that uses them.
- Use repositories only for custom queries.
- Do not put Strapi-specific concepts in the Domain layer.
- Keep MediatR request handlers (`IRequestHandler`) strictly in the Application layer, never in Infrastructure. Do not dispatch nested MediatR commands simply to catch persistence/driver exceptions.
- Encapsulate infrastructure-specific concerns (such as EF Core `DbUpdateConcurrencyException`, database-driver exceptions, and low-level scope handling) inside Infrastructure services implementing Application interfaces, keeping handlers focused on business orchestration.

## **CRITICAL: Clean Code & EF Core Standards (قوانین حیاتی کلین‌کد و دیتابیس)**

> [!IMPORTANT]
> **رعایت اصول زیر الزامی است و هرگونه تخطی از آن ممنوع است:**
> 1. **اولویت Entity Framework Core LINQ و محدودیت SQL خام:**
>    - عملیات خواندن، فیلتر، اتصال (Join)، مرتب‌سازی و ویرایش داده‌ها باید به‌صورت پیش‌فرض از طریق متدهای تایپ‌سیف **EF Core LINQ** و `DbContext` انجام شود.
>    - SQL خام فقط در موارد ضروری که جایگزینی با EF Core هزینه یا پیچیدگی نامتناسب دارد مجاز است؛ دلیل ضرورت و هزینهٔ جایگزین باید کنار پیاده‌سازی مستند شود.
>    - این استثنا باید در Infrastructure محصور، پارامتری و قابل آزمون باشد؛ الحاق ورودی به متن SQL ممنوع است. مقادیر ثابت فنی باید نام‌گذاری و دلیلشان مستند شود.
> 2. **رعایت قواعد کلین‌کد و ممنوعیت کدنویسی فشرده (No Code-Golf):**
>    - قرار دادن چندین دستور در یک خط، استفاده از سمیکالن‌های متوالی در یک خط، حذف نامتعارف براکت‌ها و فشرده‌سازی کد به قیمت کاهش خوانایی اکیداً ممنوع است.
>    - ساختار متدها و کلاس‌ها باید با فاصله‌گذاری استاندارد، شکست خطوط اصولی و نام‌گذاری واضح مطابق قراردادهای رسمی C# و اصل تک‌مسئولیتی (SRP) باشد.
> 3. **تفکیک کامل مسئولیت لایه‌ها (Separation of Concerns):**
>    - ریپازیتوری‌ها و Storeها در لایه زیرساخت (Infrastructure) صرفاً متولی پایدارسازی و کوئری موجودیت‌های خود هستند.
>    - منطق تجاری و محاسباتی، گردش کار خرید و کسر موجودی، ساخت رکوردهای Ledger و هماهنگی سرویس‌ها باید منحصراً در لایه Application قرار گیرد.
> 4. **پروتکل بازبینی کد (Code Review Protocol):**
>    - در صورت درخواست بررسی (Review) توسط کاربر، صرفاً باید موارد نقض کلین‌کد، هاردکد ناموجه، SQL خام خارج از استثنای بند ۱، خطاهای لاجیک و معماری گزارش شده و راه‌حل رفع آن‌ها بدون پرگویی و خروجی‌های طولانی اضافه ارائه شود (مطابق `docs/prompts/code-review-prompt.md`).

## Implementation rules

- Use `DateTime.UtcNow` for persisted timestamps.
- Read sensitive identity data only from JWT claims, never from the request body.
- Validate through `ValidateAsync` in `ValidationBehavior`.
- FluentValidation rules use `CascadeMode.Stop`; put asynchronous existence and uniqueness checks after inexpensive rules.
- When a handler needs a record to act on it, load it once in the handler. Use a validator for yes/no existence checks whose result is not otherwise needed.
- Keep handlers focused on high-level orchestration; extract shared or growing logic into a service or helper.
- Keep controllers thin and focused on HTTP translation: delegate orchestration to MediatR. Do not query repositories directly, create manual DI scopes (`IServiceScopeFactory`), or catch database-driver-specific exceptions (`PostgresException`) inside controllers.
- Define explicit, strongly typed DTO records for all API responses and error payloads; never return anonymous objects (`new { ... }`).
- Convert Enums explicitly to string (e.g. `.ToString()`) in API contracts to prevent unintentional numeric serialization.
- Do not match localized Persian error strings (`Result.ErrorMessage == ...`) to infer HTTP codes; use structured error constants or typed results.
- Store all user-facing strings in Persian `.resx` resources. Keep claim, permission, policy, and integration error code identifiers as constants in a static class.
- Error messages and domain exceptions must precisely match the domain operation (e.g. do not throw or return status-based or confirmation-specific error messages in cancellation or payment-method checks).
- All API commands must have corresponding FluentValidation validators with `CascadeMode.Stop` validating all input parameters.
- File and directory names across the repository must be pure ASCII without hidden Unicode control characters (such as Right-to-Left Embedding `U+202B`).

## Data changes and validation

- Every persistence-model change requires an EF Core migration and a database update.
- Financial logic (Ledger, Wallet, TopUp, Purchase) requires automated tests. For other changes, choose automated tests when they protect meaningful business logic or regression risk; otherwise verify with Swagger.

## Workflow

- For the next planned task, read sections D11–D12 of `docs/architecture/ByeMoney-Decisions.md`.
- For testing and release work, read section D12 of `docs/architecture/ByeMoney-Decisions.md` and section I15 of `docs/integration/ByeMoney-Strapi-Integration.md`. Open work is only in `TASKS.md`.
- Track existing TarhElahi master bugs in `HOTFIXES.md` for independent hotfix work or handoff to the TarhElahi developer. Track user-deferred ByeMoney work and approved integration-plan tasks in `TASKS.md`; do not mix the two. If an existing bug discovered during planned work cannot be fixed within the authorized scope, record it in `HOTFIXES.md` with evidence, responsible project, and acceptance criteria. Assign an individual only when explicitly designated by the project owner. Distinguish master, integration branches, and deployed versions; record fixes and validation without assuming publication.
- Propose a branch name for an independent feature or a substantial change. Before creating a branch, check the current branch status. Do not create one from unmerged work unless the user explicitly asks.
- **پلن و تأیید:** اگر تسک چند فایل را تغییر می‌دهد و ماهیت تحلیلی دارد (معماری، ساختار دیتابیس، API عمومی، چند ماژول، منطق مالی)، ابتدا پلن کوتاه بر پایهٔ روش پیشنهادی بده و منتظر تأیید کاربر بمان؛ پس از تأیید اجرا کن. تسک‌های کوچک و تک‌فایلی بدون پلن اجرا شوند.
- مجوز اجرای یک تسک شامل تغییر کد در دامنهٔ همان تسک، ساخت و اعمال migration روی دیتابیس توسعه و اجرای آزمون‌های لازم است. فقط برای گسترش دامنه، حذف داده یا انتشار و تغییر محیط عملیاتی، در صورت نبود مجوز قبلی تأیید بگیر؛ مجوز قبلی را دوباره نپرس. محدودیت‌های دسترسی خود برنامه همچنان برقرارند.
- **بازبینی تسک‌های مالی:** برای تسکی که فایل زیاد تغییر می‌دهد و تحلیلی/مالی است، پس از اجرا یک بازبینی مستقل با الگوی «پرامپت بازبینی تسک مالی» در `docs/prompts/code-review-prompt.md` انجام شود. بازبینی فقط گزارش می‌دهد و کد را تغییر نمی‌دهد.
- **اولویت‌بندی TASKS:** `TASKS.md` بر اساس اولویت (P0 تا P4 و مؤجل) مرتب بماند و ردیف انجام‌شده بلافاصله حذف شود.
- When preparing a task prompt for another coding agent, state the goal and hard constraints, and link the relevant sections of the project documents. Leave implementation details to code inspection unless a specific approach has already been decided.

## TarhElahi / Strapi integration

راهنمای مشترک اسناد در `docs/README.md` است. از ۱۴ دسامبر ۲۰۲۶ فرانت و بکِ سرور از شاخهٔ اتصال آمده‌اند و آن شاخه‌ها با `master` یکی شده‌اند. طبق تأیید مالک در ۲۰۲۶-۱۲-۲۴، هر سه سرویس از جمله .NET بای‌مانی و PostgreSQL روی Production مستقر هستند. کارهای باز اتصال فقط در `TASKS.md` و باگ مستقل همین سایت فقط در `HOTFIXES.md` نگهداری شوند. برای هات‌فیکس‌ها پروژهٔ مسئول را بنویسید و مسئول شخصی فقط با تعیین صریح مالک ثبت شود. برای هر شاخه سند تسک موازی نسازید. پس از اتمام، ردیف حذف شود. اگر رفتار کد عوض شد، بند تصمیم یا قرارداد همان رفتار به‌روز شود. گزارش آزمون و شرح کار تمام‌شده سند نمی‌شود.

Before work that touches TarhElahi or Strapi, read:

- `docs/integration/ByeMoney-Strapi-Integration.md`
- `docs/architecture/ByeMoney-Decisions.md`

The integration document is authoritative for API, DTO, identity, and authentication behavior. The decisions document is authoritative for architecture and business boundaries. Do not infer undefined Strapi fields or behavior; report a missing contract instead. Map proposed DTO fields explicitly to the integration contract.

`JWT_SECRET` must be at least 32 bytes. In `config/plugins.js`, both branches must explicitly set `jwtSecret: env('JWT_SECRET')`.

Initialize lazy profile-sync timestamps (for example `ProfileSyncedAt`) with `DateTime.MinValue`, so the first synchronization is not skipped.

## TarhElahi project locations

- Frontend: `D:\project\khakTaAflak\front-end`
- Backend: `D:\project\khakTaAflak\backend`

Use these paths only when the task explicitly includes the relevant TarhElahi project. Do not modify them otherwise.

## Plan documents (پلن‌ها)

- پاک‌شدن داده فقط در دیتابیس توسعه یا آزمونِ مستقل طبق مجوز همان محیط مجاز است. بای‌مانی روی Production مستقر است؛ migration باید با دادهٔ واقعی موجود سازگار باشد و حفظ داده‌های مالی، سفارش‌ها و دسترسی‌ها را تضمین کند. مسیر انتقال اضافه برای سناریوهای فرضیِ فاقد دادهٔ واقعی لازم نیست. اما تبدیل‌هایی که ذاتی خودِ تغییر Schema هستند (مثل تبدیل ستون عددی Enum به رشته) باید روی ردیف‌های موجود هم درست اجرا شوند و `Up` و `Down` هر دو از جدول دارای داده عبور کنند؛ migration نباید فقط روی دیتابیس خالی کار کند.
- پلن کوتاه و بر پایهٔ جریان کار نوشته شود. هر ادعا فقط یک خط «تأیید یا رد» با یک شاهد از کد داشته باشد؛ کد طولانی نقل نشود.
- اگر کد با سند اتصال یا سند تصمیم‌ها اختلاف داشت، کد مرجع است: اختلاف در پلن ذکر شود و اصلاح سند جزو فایل‌های تغییرکننده بیاید.
- هر کار خارج از تسک (تغییر نام جدول‌ها، پر کردن سهم نور هدیه، راه‌های مؤجل) در بخش «خارج از دامنه» پلن فهرست و در «یادداشت‌های خارج از اسکوپ» `TASKS.md` ثبت شود و در همان تسک اجرا نشود.
- وقتی چند راه وجود دارد، یک راه صریح پیشنهاد شود و دلیل آن کوتاه ذکر شود؛ فهرست کامل گزینه‌ها لازم نیست.
- اگر SDK یا دیتابیس در محیط در دسترس نیست، هر آنچه اجرا نشد جدا فهرست شود تا کاربر روی ماشین دارای SDK اجرا کند.