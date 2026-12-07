-- ============================================================================
-- اسکریپت تخصیص نقش مدیر مالی (FinanceAdmin) به کاربر استرپی در دیتابیس ByeMoney
-- کاربرد: دسترسی فقط‌خواندنی به گزارش خام سود محصولات فیزیکی (Reports.Financial.View)
-- ============================================================================

DO $$
DECLARE
    -- ⚠️ شناسه documentId کاربر مدیر مالی در استرپی را در متغیر زیر قرار دهید:
    v_strapi_document_id TEXT := 'PUT_STRAPI_FINANCE_ADMIN_DOCUMENT_ID_HERE';

    v_finance_role_id UUID := '22222222-2222-2222-2222-222222222222';
    v_internal_user_id UUID;
BEGIN
    IF v_strapi_document_id = 'PUT_STRAPI_FINANCE_ADMIN_DOCUMENT_ID_HERE' OR btrim(v_strapi_document_id) = '' THEN
        RAISE EXCEPTION 'لطفاً ابتدا شناسه documentId کاربر را در v_strapi_document_id تنظیم کنید.';
    END IF;

    -- ۱. بررسی یا ایجاد رکورد کاربر در بای‌مانی
    SELECT "Id" INTO v_internal_user_id
    FROM "Users"
    WHERE "ExternalUserId" = v_strapi_document_id;

    IF v_internal_user_id IS NULL THEN
        v_internal_user_id := gen_random_uuid();
        INSERT INTO "Users" (
            "Id",
            "ExternalUserId",
            "UserType",
            "IsActive",
            "CreatedAtUtc",
            "ProfileSyncedAt"
        )
        VALUES (
            v_internal_user_id,
            v_strapi_document_id,
            'Normal',
            TRUE,
            NOW() AT TIME ZONE 'UTC',
            '0001-01-01 00:00:00+00'
        );
        RAISE NOTICE 'کاربر جدید با شناسه بای‌مانی % برای شناسه استرپی % ایجاد شد.', v_internal_user_id, v_strapi_document_id;
    ELSE
        RAISE NOTICE 'کاربر موجود با شناسه بای‌مانی % یافت شد.', v_internal_user_id;
    END IF;

    -- ۲. تخصیص نقش FinanceAdmin به کاربر (idempotent)
    INSERT INTO "UserRoles" ("UserId", "RoleId", "CreatedAt")
    SELECT "Id", v_finance_role_id, NOW() FROM "Users" WHERE "ExternalUserId" = v_strapi_document_id
    ON CONFLICT ("UserId", "RoleId") DO NOTHING;

    RAISE NOTICE 'نقش FinanceAdmin با موفقیت به کاربر تخصیص داده شد.';
END $$;

-- ۳. بررسی و تأیید نهایی دسترسی‌ها
SELECT
    u."Id" AS "InternalUserId",
    u."ExternalUserId",
    r."Name" AS "RoleName",
    p."Code" AS "PermissionCode",
    p."Description"
FROM "Users" u
JOIN "UserRoles" ur ON u."Id" = ur."UserId"
JOIN "Roles" r ON ur."RoleId" = r."Id"
JOIN "RolePermissions" rp ON r."Id" = rp."RoleId"
JOIN "Permissions" p ON rp."PermissionId" = p."Id"
WHERE r."Name" = 'FinanceAdmin';
