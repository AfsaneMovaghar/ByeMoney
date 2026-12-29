using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    public partial class PreserveRevokedShippingRegionOperators : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "ShippingRegionOperators",
                type: "boolean",
                nullable: false,
                defaultValue: true);
        }

        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // حذف وضعیت لغو، انتساب‌های لغوشده را دوباره فعال می‌کند.
            migrationBuilder.Sql("""
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "ShippingRegionOperators" WHERE NOT "IsActive")
                    THEN
                        RAISE EXCEPTION 'Cannot downgrade while revoked shipping region assignments exist.';
                    END IF;
                END $$;
                """);
            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "ShippingRegionOperators");
        }
    }
}
