using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddSalesProfitSnapshots : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "CouponDiscountInNoor",
                table: "PhysicalProductPurchases",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ItemDiscountInNoor",
                table: "PhysicalProductPurchases",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitSupplyCostAmount",
                table: "PhysicalProductPurchases",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnitSupplyCostCurrency",
                table: "PhysicalProductPurchases",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ActualCarrierCostCurrency",
                table: "Carts",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ActualCarrierCostIrr",
                table: "Carts",
                type: "numeric(18,0)",
                precision: 18,
                scale: 0,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ActualCarrierCostRecordedAtUtc",
                table: "Carts",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "EstimatedCarrierCostIrr",
                table: "Carts",
                type: "numeric(18,0)",
                precision: 18,
                scale: 0,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PackagingAmountInNoor",
                table: "Carts",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "CouponDiscountInNoor",
                table: "CartItems",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "ItemDiscountInNoor",
                table: "CartItems",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<decimal>(
                name: "UnitSupplyCostAmount",
                table: "CartItems",
                type: "numeric(18,4)",
                precision: 18,
                scale: 4,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "UnitSupplyCostCurrency",
                table: "CartItems",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.InsertData(
                table: "Permissions",
                columns: new[] { "Id", "Code", "CreatedAtUtc", "Description", "UpdatedAt" },
                values: new object[] { new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), "Reports.Financial.View", new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "Permission to view raw financial sales and supply cost reports", null });

            migrationBuilder.InsertData(
                table: "Roles",
                columns: new[] { "Id", "CreatedAtUtc", "Name", "UpdatedAt" },
                values: new object[] { new Guid("22222222-2222-2222-2222-222222222222"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc), "FinanceAdmin", null });

            migrationBuilder.InsertData(
                table: "RolePermissions",
                columns: new[] { "PermissionId", "RoleId", "CreatedAt" },
                values: new object[] { new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), new Guid("22222222-2222-2222-2222-222222222222"), new DateTime(2026, 1, 1, 0, 0, 0, 0, DateTimeKind.Utc) });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteData(
                table: "RolePermissions",
                keyColumns: new[] { "PermissionId", "RoleId" },
                keyValues: new object[] { new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"), new Guid("22222222-2222-2222-2222-222222222222") });

            migrationBuilder.DeleteData(
                table: "Permissions",
                keyColumn: "Id",
                keyValue: new Guid("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"));

            migrationBuilder.DeleteData(
                table: "Roles",
                keyColumn: "Id",
                keyValue: new Guid("22222222-2222-2222-2222-222222222222"));

            migrationBuilder.DropColumn(
                name: "CouponDiscountInNoor",
                table: "PhysicalProductPurchases");

            migrationBuilder.DropColumn(
                name: "ItemDiscountInNoor",
                table: "PhysicalProductPurchases");

            migrationBuilder.DropColumn(
                name: "UnitSupplyCostAmount",
                table: "PhysicalProductPurchases");

            migrationBuilder.DropColumn(
                name: "UnitSupplyCostCurrency",
                table: "PhysicalProductPurchases");

            migrationBuilder.DropColumn(
                name: "ActualCarrierCostCurrency",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "ActualCarrierCostIrr",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "ActualCarrierCostRecordedAtUtc",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "EstimatedCarrierCostIrr",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "PackagingAmountInNoor",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "CouponDiscountInNoor",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "ItemDiscountInNoor",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "UnitSupplyCostAmount",
                table: "CartItems");

            migrationBuilder.DropColumn(
                name: "UnitSupplyCostCurrency",
                table: "CartItems");
        }
    }
}
