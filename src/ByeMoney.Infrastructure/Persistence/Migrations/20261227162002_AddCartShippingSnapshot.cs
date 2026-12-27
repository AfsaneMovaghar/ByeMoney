using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCartShippingSnapshot : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ShippingSnapshot",
                table: "CheckoutBatchGroups",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ShippingSnapshot",
                table: "Carts",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // بازگشت نسخهٔ قدیمی نباید snapshot ثابت ارسال و تاریخچهٔ مبدأ/منطقه را بی‌صدا حذف کند.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "Carts" WHERE "ShippingSnapshot" IS NOT NULL)
                        OR EXISTS (SELECT 1 FROM "CheckoutBatchGroups" WHERE "ShippingSnapshot" IS NOT NULL)
                    THEN
                        RAISE EXCEPTION 'Cannot downgrade AddCartShippingSnapshot while frozen shipping snapshots exist.';
                    END IF;
                END $$;
                """);

            migrationBuilder.DropColumn(
                name: "ShippingSnapshot",
                table: "CheckoutBatchGroups");

            migrationBuilder.DropColumn(
                name: "ShippingSnapshot",
                table: "Carts");
        }
    }
}
