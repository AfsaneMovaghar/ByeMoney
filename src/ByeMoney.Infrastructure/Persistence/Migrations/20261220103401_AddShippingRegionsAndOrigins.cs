using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

#pragma warning disable CA1814 // Prefer jagged arrays over multidimensional

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddShippingRegionsAndOrigins : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShippingRegions",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    SellerId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    Code = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShippingRegions", x => x.Id);
                    table.UniqueConstraint("AK_ShippingRegions_Id_SellerId", x => new { x.Id, x.SellerId });
                    table.CheckConstraint("CK_ShippingRegions_Code_Format", "\"Code\" ~ '^[a-z0-9]+(?:-[a-z0-9]+)*$'");
                    table.CheckConstraint("CK_ShippingRegions_DisplayName_NotBlank", "btrim(\"DisplayName\") <> ''");
                    table.CheckConstraint("CK_ShippingRegions_SellerId", "\"SellerId\" IN ('TARHE_ELAHI', 'BUYMONEY')");
                });

            migrationBuilder.CreateTable(
                name: "ShippingOrigins",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    OriginId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    SellerId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    DisplayName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    RegionId = table.Column<Guid>(type: "uuid", nullable: true),
                    SenderFirstName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SenderLastName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SenderMobileNo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SenderTelephoneNo = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SenderCompanyName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    SenderNationalCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SenderAddress = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    SenderCityId = table.Column<int>(type: "integer", nullable: true),
                    SenderCityName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    SenderPostCode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    SenderLat = table.Column<double>(type: "double precision", nullable: true),
                    SenderLon = table.Column<double>(type: "double precision", nullable: true),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false, defaultValue: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShippingOrigins", x => x.Id);
                    table.CheckConstraint("CK_ShippingOrigins_DisplayName_NotBlank", "btrim(\"DisplayName\") <> ''");
                    table.CheckConstraint("CK_ShippingOrigins_OriginId_Format", "\"OriginId\" ~ '^[a-z0-9]+(?:-[a-z0-9]+)*$'");
                    table.CheckConstraint("CK_ShippingOrigins_SellerId", "\"SellerId\" IN ('TARHE_ELAHI', 'BUYMONEY')");
                    table.CheckConstraint("CK_ShippingOrigins_SenderProfile", "(\"SenderFirstName\" IS NULL AND \"SenderLastName\" IS NULL AND \"SenderMobileNo\" IS NULL AND \"SenderTelephoneNo\" IS NULL AND \"SenderCompanyName\" IS NULL AND \"SenderNationalCode\" IS NULL AND \"SenderAddress\" IS NULL AND \"SenderCityId\" IS NULL AND \"SenderCityName\" IS NULL AND \"SenderPostCode\" IS NULL AND \"SenderLat\" IS NULL AND \"SenderLon\" IS NULL)\nOR\n(\"SenderFirstName\" IS NOT NULL AND btrim(\"SenderFirstName\") <> ''\n AND \"SenderLastName\" IS NOT NULL AND btrim(\"SenderLastName\") <> ''\n AND \"SenderMobileNo\" IS NOT NULL AND btrim(\"SenderMobileNo\") <> ''\n AND \"SenderTelephoneNo\" IS NOT NULL AND btrim(\"SenderTelephoneNo\") <> ''\n AND \"SenderAddress\" IS NOT NULL AND btrim(\"SenderAddress\") <> ''\n AND \"SenderCityId\" IS NOT NULL AND \"SenderCityId\" >= 1\n AND \"SenderCityName\" IS NOT NULL AND btrim(\"SenderCityName\") <> ''\n AND ((\"SenderLat\" IS NULL AND \"SenderLon\" IS NULL)\n      OR (\"SenderLat\" IS NOT NULL AND \"SenderLon\" IS NOT NULL\n          AND \"SenderLat\" >= -90 AND \"SenderLat\" <= 90\n          AND \"SenderLon\" >= -180 AND \"SenderLon\" <= 180)))");
                    table.CheckConstraint("CK_ShippingOrigins_TarheElahiRegionRequired", "\"SellerId\" <> 'TARHE_ELAHI' OR \"RegionId\" IS NOT NULL");
                    table.ForeignKey(
                        name: "FK_ShippingOrigins_ShippingRegions_RegionId_SellerId",
                        columns: x => new { x.RegionId, x.SellerId },
                        principalTable: "ShippingRegions",
                        principalColumns: new[] { "Id", "SellerId" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "ShippingRegions",
                columns: new[] { "Id", "Code", "CreatedAtUtc", "DisplayName", "IsActive", "SellerId", "UpdatedAt" },
                values: new object[,]
                {
                    { new Guid("c2200001-0000-0000-0000-000000000001"), "north", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "شمال", true, "TARHE_ELAHI", null },
                    { new Guid("c2200001-0000-0000-0000-000000000002"), "south", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "جنوب", true, "TARHE_ELAHI", null },
                    { new Guid("c2200001-0000-0000-0000-000000000003"), "east", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "شرق", true, "TARHE_ELAHI", null },
                    { new Guid("c2200001-0000-0000-0000-000000000004"), "west", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "غرب", true, "TARHE_ELAHI", null }
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShippingOrigins_OriginId",
                table: "ShippingOrigins",
                column: "OriginId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ShippingOrigins_RegionId_SellerId",
                table: "ShippingOrigins",
                columns: new[] { "RegionId", "SellerId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShippingOrigins_SellerId_IsActive",
                table: "ShippingOrigins",
                columns: new[] { "SellerId", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_ShippingRegions_SellerId_Code",
                table: "ShippingRegions",
                columns: new[] { "SellerId", "Code" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShippingOrigins");

            migrationBuilder.DropTable(
                name: "ShippingRegions");
        }
    }
}
