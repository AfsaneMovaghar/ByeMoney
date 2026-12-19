using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ByeMoney.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCheckoutBatches : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "CheckoutBatchId",
                table: "TopUpRequests",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CheckoutBatchId",
                table: "Carts",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CheckoutBatches",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    BuyerId = table.Column<Guid>(type: "uuid", nullable: false),
                    BuyerExternalUserId = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ScopeId = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    CouponCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    QuoteVersion = table.Column<Guid>(type: "uuid", nullable: true),
                    Totals_OriginalTotalInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    Totals_ItemDiscountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    Totals_CouponDiscountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    Totals_ShippingAmountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    Totals_PriceInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    ShippingAddress = table.Column<string>(type: "jsonb", nullable: true),
                    PaymentOperationId = table.Column<Guid>(type: "uuid", nullable: true),
                    Status = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    SyncStatus = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    ReasonCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdatedAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    RecoveryAttempts = table.Column<int>(type: "integer", nullable: false),
                    NextAttemptAtUtc = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    LastRecoveryErrorCode = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    Selection = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckoutBatches", x => x.Id);
                    table.UniqueConstraint("AK_CheckoutBatches_Id_BuyerId_ScopeId", x => new { x.Id, x.BuyerId, x.ScopeId });
                    table.CheckConstraint("CK_CheckoutBatches_PaymentOperation", "(\"Status\" = 'Paid' AND \"PaymentOperationId\" IS NOT NULL AND \"PaymentOperationId\" = \"Id\") OR (\"Status\" <> 'Paid' AND \"PaymentOperationId\" IS NULL)");
                    table.CheckConstraint("CK_CheckoutBatches_QuoteVersion", "\"Status\" NOT IN ('Ready', 'AwaitingTopUp', 'Finalizing', 'Paid') OR \"QuoteVersion\" IS NOT NULL");
                    table.CheckConstraint("CK_CheckoutBatches_ScopeId", "\"ScopeId\" IN ('TARHE_ELAHI', 'BUYMONEY')");
                    table.ForeignKey(
                        name: "FK_CheckoutBatches_Users_BuyerId",
                        column: x => x.BuyerId,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CheckoutBatchGroups",
                columns: table => new
                {
                    CartId = table.Column<Guid>(type: "uuid", nullable: false),
                    CheckoutBatchId = table.Column<Guid>(type: "uuid", nullable: false),
                    ReservationId = table.Column<Guid>(type: "uuid", nullable: false),
                    GroupKey = table.Column<string>(type: "character varying(57)", maxLength: 57, nullable: false),
                    ShippingOriginId = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    ShippingOriginLabel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ShippingRuleLabel = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    ShippingOriginCityId = table.Column<int>(type: "integer", nullable: true),
                    PackagingAmountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    EstimatedCarrierCostIrr = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: true),
                    RequestPostexPackaging = table.Column<bool>(type: "boolean", nullable: false),
                    Totals_OriginalTotalInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: false),
                    Totals_ItemDiscountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: false),
                    Totals_CouponDiscountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: false),
                    Totals_ShippingAmountInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: false),
                    Totals_PriceInNoor = table.Column<decimal>(type: "numeric(18,0)", precision: 18, scale: 0, nullable: false),
                    Items = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CheckoutBatchGroups", x => x.CartId);
                    table.UniqueConstraint("AK_CheckoutBatchGroups_CheckoutBatchId_CartId_ReservationId", x => new { x.CheckoutBatchId, x.CartId, x.ReservationId });
                    table.ForeignKey(
                        name: "FK_CheckoutBatchGroups_CheckoutBatches_CheckoutBatchId",
                        column: x => x.CheckoutBatchId,
                        principalTable: "CheckoutBatches",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TopUpRequests_CheckoutBatchId",
                table: "TopUpRequests",
                column: "CheckoutBatchId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TopUpRequests_CheckoutBatchId_UserId_ScopeId",
                table: "TopUpRequests",
                columns: new[] { "CheckoutBatchId", "UserId", "ScopeId" });

            migrationBuilder.AddCheckConstraint(
                name: "CK_TopUpRequests_CheckoutBatchLink",
                table: "TopUpRequests",
                sql: "\"CheckoutBatchId\" IS NULL OR (\"CartId\" IS NULL AND \"PendingItems\" = '[]'::jsonb AND \"PaymentMethod\" = 'Gateway')");

            migrationBuilder.CreateIndex(
                name: "IX_Carts_CheckoutBatchId_BuyerId_ScopeId",
                table: "Carts",
                columns: new[] { "CheckoutBatchId", "BuyerId", "ScopeId" });

            migrationBuilder.CreateIndex(
                name: "IX_Carts_CheckoutBatchId_Id_ReservationId",
                table: "Carts",
                columns: new[] { "CheckoutBatchId", "Id", "ReservationId" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Carts_BatchChild",
                table: "Carts",
                sql: "\"CheckoutBatchId\" IS NULL OR (\"Status\" = 'Paid' AND \"TopUpRequestId\" IS NULL AND \"CreatedByAdminUserId\" IS NULL AND \"AdminFreeReason\" IS NULL)");

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutBatches_Active_BuyerId_ScopeId",
                table: "CheckoutBatches",
                columns: new[] { "BuyerId", "ScopeId" },
                unique: true,
                filter: "\"Status\" IN ('Preparing', 'Ready', 'AwaitingTopUp', 'Finalizing')");

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutBatches_NextAttemptAtUtc_UpdatedAtUtc",
                table: "CheckoutBatches",
                columns: new[] { "NextAttemptAtUtc", "UpdatedAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutBatches_PaymentOperationId",
                table: "CheckoutBatches",
                column: "PaymentOperationId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutBatchGroups_CheckoutBatchId_GroupKey",
                table: "CheckoutBatchGroups",
                columns: new[] { "CheckoutBatchId", "GroupKey" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CheckoutBatchGroups_ReservationId",
                table: "CheckoutBatchGroups",
                column: "ReservationId",
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "FK_Carts_CheckoutBatchGroups_CheckoutBatchId_Id_ReservationId",
                table: "Carts",
                columns: new[] { "CheckoutBatchId", "Id", "ReservationId" },
                principalTable: "CheckoutBatchGroups",
                principalColumns: new[] { "CheckoutBatchId", "CartId", "ReservationId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Carts_CheckoutBatches_CheckoutBatchId_BuyerId_ScopeId",
                table: "Carts",
                columns: new[] { "CheckoutBatchId", "BuyerId", "ScopeId" },
                principalTable: "CheckoutBatches",
                principalColumns: new[] { "Id", "BuyerId", "ScopeId" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TopUpRequests_CheckoutBatches_CheckoutBatchId_UserId_ScopeId",
                table: "TopUpRequests",
                columns: new[] { "CheckoutBatchId", "UserId", "ScopeId" },
                principalTable: "CheckoutBatches",
                principalColumns: new[] { "Id", "BuyerId", "ScopeId" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // حذف پیوند، سفارش‌های گروهی را وارد بازیابی مستقل قدیمی می‌کند.
            // بررسی باید در تراکنش مهاجرت و پیش از تغییر ساختار انجام شود.
            migrationBuilder.Sql("""
                LOCK TABLE "CheckoutBatches" IN ACCESS EXCLUSIVE MODE;
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM "CheckoutBatches") THEN
                        RAISE EXCEPTION 'Cannot remove checkout batches while batch records exist.';
                    END IF;
                END
                $$;
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Carts_CheckoutBatchGroups_CheckoutBatchId_Id_ReservationId",
                table: "Carts");

            migrationBuilder.DropForeignKey(
                name: "FK_Carts_CheckoutBatches_CheckoutBatchId_BuyerId_ScopeId",
                table: "Carts");

            migrationBuilder.DropForeignKey(
                name: "FK_TopUpRequests_CheckoutBatches_CheckoutBatchId_UserId_ScopeId",
                table: "TopUpRequests");

            migrationBuilder.DropTable(
                name: "CheckoutBatchGroups");

            migrationBuilder.DropTable(
                name: "CheckoutBatches");

            migrationBuilder.DropIndex(
                name: "IX_TopUpRequests_CheckoutBatchId",
                table: "TopUpRequests");

            migrationBuilder.DropIndex(
                name: "IX_TopUpRequests_CheckoutBatchId_UserId_ScopeId",
                table: "TopUpRequests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TopUpRequests_CheckoutBatchLink",
                table: "TopUpRequests");

            migrationBuilder.DropIndex(
                name: "IX_Carts_CheckoutBatchId_BuyerId_ScopeId",
                table: "Carts");

            migrationBuilder.DropIndex(
                name: "IX_Carts_CheckoutBatchId_Id_ReservationId",
                table: "Carts");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Carts_BatchChild",
                table: "Carts");

            migrationBuilder.DropColumn(
                name: "CheckoutBatchId",
                table: "TopUpRequests");

            migrationBuilder.DropColumn(
                name: "CheckoutBatchId",
                table: "Carts");
        }
    }
}
