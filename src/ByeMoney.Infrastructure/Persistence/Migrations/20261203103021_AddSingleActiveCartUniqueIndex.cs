using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSingleActiveCartUniqueIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // پاک‌سازی سبدهای فعال تکراری پیشین به ازای هر (BuyerId, ScopeId):
            // اولویت نگهداری با AwaitingTopUp (به‌ویژه دارای شارژ Confirmed غیر استثنایی) و سپس جدیدترین سبد است.
            migrationBuilder.Sql("""
                WITH ranked AS (
                    SELECT c."Id",
                           c."Status",
                           c."ExpiresAtUtc",
                           ROW_NUMBER() OVER (
                               PARTITION BY c."BuyerId", c."ScopeId"
                               ORDER BY
                                   CASE
                                       WHEN c."Status" = 'AwaitingTopUp' AND t."Status" = 'Confirmed' AND COALESCE(t."IsExceptionalConfirmation", FALSE) = FALSE THEN 0
                                       WHEN c."Status" = 'AwaitingTopUp' THEN 1
                                       ELSE 2
                                   END,
                                   c."UpdatedAtUtc" DESC,
                                   c."CreatedAtUtc" DESC,
                                   c."Id" DESC
                           ) AS rn
                    FROM "Carts" c
                    LEFT JOIN "TopUpRequests" t ON c."TopUpRequestId" = t."Id"
                    WHERE c."Status" IN ('Preparing', 'Ready', 'AwaitingTopUp')
                      AND c."CreatedByAdminUserId" IS NULL
                )
                UPDATE "Carts" c
                SET "Status" = CASE
                        WHEN r."Status" IN ('Preparing', 'Ready') AND r."ExpiresAtUtc" <= CURRENT_TIMESTAMP
                            THEN 'Expired'
                        ELSE 'Failed'
                    END,
                    "UpdatedAtUtc" = CURRENT_TIMESTAMP
                FROM ranked r
                WHERE c."Id" = r."Id"
                  AND r.rn > 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Carts_Active_BuyerId_ScopeId",
                table: "Carts",
                columns: new[] { "BuyerId", "ScopeId" },
                unique: true,
                filter: "\"Status\" IN ('Preparing', 'Ready', 'AwaitingTopUp') AND \"CreatedByAdminUserId\" IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Carts_Active_BuyerId_ScopeId",
                table: "Carts");
        }
    }
}
