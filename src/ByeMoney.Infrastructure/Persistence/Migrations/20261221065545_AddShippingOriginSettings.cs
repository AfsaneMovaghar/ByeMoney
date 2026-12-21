using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddShippingOriginSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShippingOriginSettings",
                columns: table => new
                {
                    ShippingOriginId = table.Column<Guid>(type: "uuid", nullable: false),
                    CostMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    FixedAmountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    FreeShippingThresholdInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    PackagingMode = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    PackagingAmountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: false, defaultValue: 0m),
                    CollectionType = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    CourierCode = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    ServiceType = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShippingOriginSettings", x => x.ShippingOriginId);
                    table.CheckConstraint("CK_ShippingOriginSettings_CollectionType", "\"CollectionType\" IN ('pick_up', 'courier_drop_off', 'postex_drop_off')");
                    table.CheckConstraint("CK_ShippingOriginSettings_CostMode", "\"CostMode\" IN ('Fixed', 'Postex')");
                    table.CheckConstraint("CK_ShippingOriginSettings_CourierCode", "\"CourierCode\" ~ '^[A-Z][A-Z0-9_]{0,31}$'");
                    table.CheckConstraint("CK_ShippingOriginSettings_FixedAmount", "\"FixedAmountInNoor\" IS NULL OR \"FixedAmountInNoor\" >= 0");
                    table.CheckConstraint("CK_ShippingOriginSettings_FixedModeRequiresAmount", "\"CostMode\" <> 'Fixed' OR \"FixedAmountInNoor\" IS NOT NULL");
                    table.CheckConstraint("CK_ShippingOriginSettings_FreeThreshold", "\"FreeShippingThresholdInNoor\" IS NULL OR \"FreeShippingThresholdInNoor\" >= 0");
                    table.CheckConstraint("CK_ShippingOriginSettings_PackagingAmount", "\"PackagingAmountInNoor\" >= 0");
                    table.CheckConstraint("CK_ShippingOriginSettings_PackagingMode", "\"PackagingMode\" IN ('Manual', 'Postex')");
                    table.CheckConstraint("CK_ShippingOriginSettings_ServiceType", "\"ServiceType\" ~ '^[A-Z][A-Z0-9_]{0,31}$'");
                    table.ForeignKey(
                        name: "FK_ShippingOriginSettings_ShippingOrigins_ShippingOriginId",
                        column: x => x.ShippingOriginId,
                        principalTable: "ShippingOrigins",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShippingOriginSettings");
        }
    }
}
