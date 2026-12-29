using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddShippingRegionOperators : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ShippingRegionOperators",
                columns: table => new
                {
                    RegionId = table.Column<Guid>(type: "uuid", nullable: false),
                    UserId = table.Column<Guid>(type: "uuid", nullable: false),
                    SellerId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ShippingRegionOperators", x => new { x.RegionId, x.UserId });
                    table.CheckConstraint("CK_ShippingRegionOperators_SellerId", "\"SellerId\" IN ('TARHE_ELAHI', 'BUYMONEY')");
                    table.ForeignKey(
                        name: "FK_ShippingRegionOperators_ShippingRegions_RegionId_SellerId",
                        columns: x => new { x.RegionId, x.SellerId },
                        principalTable: "ShippingRegions",
                        principalColumns: new[] { "Id", "SellerId" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ShippingRegionOperators_Users_UserId",
                        column: x => x.UserId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ShippingRegionOperators_RegionId_SellerId",
                table: "ShippingRegionOperators",
                columns: new[] { "RegionId", "SellerId" });

            migrationBuilder.CreateIndex(
                name: "IX_ShippingRegionOperators_UserId_SellerId",
                table: "ShippingRegionOperators",
                columns: new[] { "UserId", "SellerId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ShippingRegionOperators");
        }
    }
}
