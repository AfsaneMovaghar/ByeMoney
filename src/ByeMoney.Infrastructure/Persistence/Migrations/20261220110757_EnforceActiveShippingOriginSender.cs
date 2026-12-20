using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class EnforceActiveShippingOriginSender : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "IsActive",
                table: "ShippingOrigins",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShippingOrigins_ActiveSender",
                table: "ShippingOrigins",
                sql: "NOT \"IsActive\" OR (\n    \"SenderFirstName\" IS NOT NULL\n    AND btrim(\"SenderMobileNo\") <> '09120000000'\n    AND btrim(\"SenderTelephoneNo\") <> '02100000000'\n    AND btrim(\"SenderAddress\") NOT IN ('رامسر', 'تبریز')\n    AND btrim(\"SenderAddress\") <> btrim(\"SenderCityName\"))");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShippingOrigins_ActiveSender",
                table: "ShippingOrigins");

            migrationBuilder.AlterColumn<bool>(
                name: "IsActive",
                table: "ShippingOrigins",
                type: "boolean",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);
        }
    }
}
