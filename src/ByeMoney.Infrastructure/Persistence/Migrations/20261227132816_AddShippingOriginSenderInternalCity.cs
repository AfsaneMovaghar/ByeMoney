using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddShippingOriginSenderInternalCity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_ShippingOrigins_SenderProfile",
                table: "ShippingOrigins");

            migrationBuilder.AddColumn<Guid>(
                name: "SenderInternalCityId",
                table: "ShippingOrigins",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShippingOrigins_SenderInternalCityId",
                table: "ShippingOrigins",
                column: "SenderInternalCityId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShippingOrigins_SenderProfile",
                table: "ShippingOrigins",
                sql: "(\"SenderFirstName\" IS NULL AND \"SenderLastName\" IS NULL AND \"SenderMobileNo\" IS NULL AND \"SenderTelephoneNo\" IS NULL AND \"SenderCompanyName\" IS NULL AND \"SenderNationalCode\" IS NULL AND \"SenderAddress\" IS NULL AND \"SenderCityId\" IS NULL AND \"SenderCityName\" IS NULL AND \"SenderInternalCityId\" IS NULL AND \"SenderPostCode\" IS NULL AND \"SenderLat\" IS NULL AND \"SenderLon\" IS NULL)\r\nOR\r\n(\"SenderFirstName\" IS NOT NULL AND btrim(\"SenderFirstName\") <> ''\r\n AND \"SenderLastName\" IS NOT NULL AND btrim(\"SenderLastName\") <> ''\r\n AND \"SenderMobileNo\" IS NOT NULL AND btrim(\"SenderMobileNo\") <> ''\r\n AND \"SenderTelephoneNo\" IS NOT NULL AND btrim(\"SenderTelephoneNo\") <> ''\r\n AND \"SenderAddress\" IS NOT NULL AND btrim(\"SenderAddress\") <> ''\r\n AND \"SenderCityId\" IS NOT NULL AND \"SenderCityId\" >= 1\r\n AND \"SenderCityName\" IS NOT NULL AND btrim(\"SenderCityName\") <> ''\r\n AND ((\"SenderLat\" IS NULL AND \"SenderLon\" IS NULL)\r\n      OR (\"SenderLat\" IS NOT NULL AND \"SenderLon\" IS NOT NULL\r\n          AND \"SenderLat\" >= -90 AND \"SenderLat\" <= 90\r\n          AND \"SenderLon\" >= -180 AND \"SenderLon\" <= 180)))");

            migrationBuilder.AddForeignKey(
                name: "FK_ShippingOrigins_Cities_SenderInternalCityId",
                table: "ShippingOrigins",
                column: "SenderInternalCityId",
                principalTable: "Cities",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // نگاشت قطعی پروفایل‌های قبلی فقط با تطابق هم‌زمان کد یکتای پستکس و نام رسمی شهر؛
            // موارد مغایر بدون بازنویسی خودکار برای انتخاب مجدد NULL باقی می‌مانند.
            migrationBuilder.Sql("""
                UPDATE "ShippingOrigins" AS so
                SET "SenderInternalCityId" = c."Id"
                FROM "Cities" AS c
                WHERE so."SenderCityId" IS NOT NULL
                  AND so."SenderInternalCityId" IS NULL
                  AND c."PostexCode" = so."SenderCityId"
                  AND btrim(c."Name") = btrim(so."SenderCityName");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ShippingOrigins_Cities_SenderInternalCityId",
                table: "ShippingOrigins");

            migrationBuilder.DropIndex(
                name: "IX_ShippingOrigins_SenderInternalCityId",
                table: "ShippingOrigins");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ShippingOrigins_SenderProfile",
                table: "ShippingOrigins");

            migrationBuilder.DropColumn(
                name: "SenderInternalCityId",
                table: "ShippingOrigins");

            migrationBuilder.AddCheckConstraint(
                name: "CK_ShippingOrigins_SenderProfile",
                table: "ShippingOrigins",
                sql: "(\"SenderFirstName\" IS NULL AND \"SenderLastName\" IS NULL AND \"SenderMobileNo\" IS NULL AND \"SenderTelephoneNo\" IS NULL AND \"SenderCompanyName\" IS NULL AND \"SenderNationalCode\" IS NULL AND \"SenderAddress\" IS NULL AND \"SenderCityId\" IS NULL AND \"SenderCityName\" IS NULL AND \"SenderPostCode\" IS NULL AND \"SenderLat\" IS NULL AND \"SenderLon\" IS NULL)\r\nOR\r\n(\"SenderFirstName\" IS NOT NULL AND btrim(\"SenderFirstName\") <> ''\r\n AND \"SenderLastName\" IS NOT NULL AND btrim(\"SenderLastName\") <> ''\r\n AND \"SenderMobileNo\" IS NOT NULL AND btrim(\"SenderMobileNo\") <> ''\r\n AND \"SenderTelephoneNo\" IS NOT NULL AND btrim(\"SenderTelephoneNo\") <> ''\r\n AND \"SenderAddress\" IS NOT NULL AND btrim(\"SenderAddress\") <> ''\r\n AND \"SenderCityId\" IS NOT NULL AND \"SenderCityId\" >= 1\r\n AND \"SenderCityName\" IS NOT NULL AND btrim(\"SenderCityName\") <> ''\r\n AND ((\"SenderLat\" IS NULL AND \"SenderLon\" IS NULL)\r\n      OR (\"SenderLat\" IS NOT NULL AND \"SenderLon\" IS NOT NULL\r\n          AND \"SenderLat\" >= -90 AND \"SenderLat\" <= 90\r\n          AND \"SenderLon\" >= -180 AND \"SenderLon\" <= 180)))");
        }
    }
}
