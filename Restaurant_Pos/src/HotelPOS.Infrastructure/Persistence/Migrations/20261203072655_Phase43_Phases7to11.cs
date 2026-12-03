using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// One migration for Phases 7-11 (code-only integration): Phase 8 kitchen amendments and KOT print flags,
    /// Phase 9 cashier workspace flags, Phase 10 GST/payment/shift tables and columns, Phase 11 stock flags.
    /// Phase 7 has no schema. Data backfills are at the end of Up.
    /// </summary>
    public partial class Phase43_Phases7to11 : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_StockMovements_Type",
                table: "StockMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PrintLogs_DocumentType",
                table: "PrintLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentTemplates_DocumentType",
                table: "DocumentTemplates");

            migrationBuilder.AddColumn<bool>(
                name: "IsAutoPrint",
                table: "PrintLogs",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "OriginalFlag",
                table: "PrintLogs",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsReversal",
                table: "Payments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "ReceiptPrintStatus",
                table: "Payments",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "Verification",
                table: "PaymentMethods",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "ManuallyUnavailable",
                table: "MenuItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "RequiresPreparation",
                table: "MenuItems",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<decimal>(
                name: "StockUnitsPerPortion",
                table: "MenuItemPortions",
                type: "numeric(9,3)",
                precision: 9,
                scale: 3,
                nullable: false,
                defaultValue: 1m);

            migrationBuilder.AddColumn<string>(
                name: "ChairsLabelAtCreate",
                table: "KitchenOrders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "CollectedBy",
                table: "KitchenOrders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LastRecallReason",
                table: "KitchenOrders",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LastRecalledAt",
                table: "KitchenOrders",
                type: "timestamp(3) with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "RecallCount",
                table: "KitchenOrders",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "TableLabelAtCreate",
                table: "KitchenOrders",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "UncollectedNotifiedAt",
                table: "KitchenOrders",
                type: "timestamp(3) with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WaiterNameAtCreate",
                table: "KitchenOrders",
                type: "character varying(120)",
                maxLength: 120,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ClosingSnapshotJson",
                table: "CashShifts",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReopenCount",
                table: "CashShifts",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "SellerSnapshotJson",
                table: "Bills",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "SplitOriginalGrandTotal",
                table: "Bills",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "HsnSac",
                table: "BillItems",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "ItemDiscountAmount",
                table: "BillItems",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AddColumn<string>(
                name: "ItemDiscountReason",
                table: "BillItems",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "CashAdjustments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ShiftId = table.Column<int>(type: "integer", nullable: false),
                    Amount = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ApprovedBy = table.Column<int>(type: "integer", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashAdjustments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CashAdjustments_CashShifts_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "CashShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashShiftMethodCounts",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ShiftId = table.Column<int>(type: "integer", nullable: false),
                    PaymentMethodId = table.Column<int>(type: "integer", nullable: false),
                    Expected = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false),
                    Counted = table.Column<decimal>(type: "numeric(12,2)", precision: 12, scale: 2, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashShiftMethodCounts", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CashShiftMethodCounts_CashShifts_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "CashShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_CashShiftMethodCounts_PaymentMethods_PaymentMethodId",
                        column: x => x.PaymentMethodId,
                        principalTable: "PaymentMethods",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CashShiftRevisions",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ShiftId = table.Column<int>(type: "integer", nullable: false),
                    Revision = table.Column<int>(type: "integer", nullable: false),
                    SnapshotJson = table.Column<string>(type: "jsonb", nullable: false),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ApprovedBy = table.Column<int>(type: "integer", nullable: true),
                    At = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CashShiftRevisions", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CashShiftRevisions_CashShifts_ShiftId",
                        column: x => x.ShiftId,
                        principalTable: "CashShifts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KitchenVoidTickets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    KitchenOrderId = table.Column<int>(type: "integer", nullable: false),
                    PreparationStationId = table.Column<int>(type: "integer", nullable: false),
                    SlipNumber = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    IsCancel = table.Column<bool>(type: "boolean", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenVoidTickets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_KitchenVoidTickets_KitchenOrders_KitchenOrderId",
                        column: x => x.KitchenOrderId,
                        principalTable: "KitchenOrders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_KitchenVoidTickets_PreparationStations_PreparationStationId",
                        column: x => x.PreparationStationId,
                        principalTable: "PreparationStations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "KitchenOrderAmendments",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    KitchenVoidTicketId = table.Column<int>(type: "integer", nullable: false),
                    KitchenOrderId = table.Column<int>(type: "integer", nullable: false),
                    OrderItemId = table.Column<int>(type: "integer", nullable: false),
                    ItemName = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    Kind = table.Column<int>(type: "integer", nullable: false),
                    OldQuantity = table.Column<int>(type: "integer", nullable: false),
                    NewQuantity = table.Column<int>(type: "integer", nullable: false),
                    OldNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    NewNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    WasteRecorded = table.Column<bool>(type: "boolean", nullable: false),
                    ApprovedBy = table.Column<int>(type: "integer", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_KitchenOrderAmendments", x => x.Id);
                    table.CheckConstraint("CK_KitchenOrderAmendments_Kind", "\"Kind\" IN (1, 2, 3, 4)");
                    table.ForeignKey(
                        name: "FK_KitchenOrderAmendments_KitchenVoidTickets_KitchenVoidTicket~",
                        column: x => x.KitchenVoidTicketId,
                        principalTable: "KitchenVoidTickets",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockMovements_Type",
                table: "StockMovements",
                sql: "\"Type\" BETWEEN 1 AND 7");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PrintLogs_DocumentType",
                table: "PrintLogs",
                sql: "\"DocumentType\" IN (1, 2, 3, 4)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentTemplates_DocumentType",
                table: "DocumentTemplates",
                sql: "\"DocumentType\" IN (1, 2, 3, 4)");

            migrationBuilder.CreateIndex(
                name: "IX_CashAdjustments_At",
                table: "CashAdjustments",
                column: "At");

            migrationBuilder.CreateIndex(
                name: "IX_CashAdjustments_ShiftId",
                table: "CashAdjustments",
                column: "ShiftId");

            migrationBuilder.CreateIndex(
                name: "IX_CashShiftMethodCounts_PaymentMethodId",
                table: "CashShiftMethodCounts",
                column: "PaymentMethodId");

            migrationBuilder.CreateIndex(
                name: "IX_CashShiftMethodCounts_ShiftId_PaymentMethodId",
                table: "CashShiftMethodCounts",
                columns: new[] { "ShiftId", "PaymentMethodId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CashShiftRevisions_ShiftId_Revision",
                table: "CashShiftRevisions",
                columns: new[] { "ShiftId", "Revision" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_KitchenOrderAmendments_KitchenOrderId",
                table: "KitchenOrderAmendments",
                column: "KitchenOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_KitchenOrderAmendments_KitchenVoidTicketId",
                table: "KitchenOrderAmendments",
                column: "KitchenVoidTicketId");

            migrationBuilder.CreateIndex(
                name: "IX_KitchenOrderAmendments_OrderItemId",
                table: "KitchenOrderAmendments",
                column: "OrderItemId");

            migrationBuilder.CreateIndex(
                name: "IX_KitchenVoidTickets_KitchenOrderId",
                table: "KitchenVoidTickets",
                column: "KitchenOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_KitchenVoidTickets_PreparationStationId_CreatedAt",
                table: "KitchenVoidTickets",
                columns: new[] { "PreparationStationId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_KitchenVoidTickets_SlipNumber",
                table: "KitchenVoidTickets",
                column: "SlipNumber",
                unique: true);

            // ---- Backfills (idempotent; see .chatgpt/enterprise-pos-final/evidence/p8..p11-notes.md) ----

            // Phase 8 (KIT-010): freeze the ticket header of OPEN tickets (New..Ready); finished tickets keep NULL and read live data.
            migrationBuilder.Sql("""
                UPDATE "KitchenOrders" k SET "WaiterNameAtCreate" = u."DisplayName"
                FROM "Orders" o JOIN "Users" u ON u."Id" = o."WaiterId"
                WHERE o."Id" = k."OrderId" AND k."WaiterNameAtCreate" IS NULL AND k."Status" IN (1,2,3,4);
                """);
            migrationBuilder.Sql("""
                UPDATE "KitchenOrders" k SET "TableLabelAtCreate" = t."Code"
                FROM "Orders" o JOIN "Tables" t ON t."Id" = o."TableId"
                WHERE o."Id" = k."OrderId" AND k."TableLabelAtCreate" IS NULL AND k."Status" IN (1,2,3,4);
                """);

            // Phase 10 (BIL-007): HSN of bill lines from the live menu value.
            migrationBuilder.Sql("""
                UPDATE "BillItems" bi SET "HsnSac" = mi."HsnSac"
                FROM "OrderItems" oi JOIN "MenuItems" mi ON mi."Id" = oi."MenuItemId"
                WHERE oi."Id" = bi."OrderItemId" AND bi."HsnSac" IS NULL AND mi."HsnSac" IS NOT NULL;
                """);

            // Phase 10 (SHF-007): variance of already closed shifts (2 HandedOver, 3 Closed, 4 ForceClosed) becomes one adjustment row.
            migrationBuilder.Sql("""
                INSERT INTO "CashAdjustments" ("ShiftId","Amount","Reason","ApprovedBy","At","CreatedAt")
                SELECT s."Id", s."Variance", COALESCE(s."VarianceReason", s."ForcedReason", 'Variance at close (backfilled)'), s."VarianceApprovedBy", COALESCE(s."ClosedAt", now()), now()
                FROM "CashShifts" s
                WHERE s."Status" IN (2,3,4) AND s."Variance" IS NOT NULL AND s."Variance" <> 0
                  AND NOT EXISTS (SELECT 1 FROM "CashAdjustments" a WHERE a."ShiftId" = s."Id");
                """);

            // Phase 11 (STK-004): a dish that is off while it has stock, or is not counted, was switched off by hand.
            migrationBuilder.Sql("""
                UPDATE "MenuItems" SET "ManuallyUnavailable" = true
                WHERE "IsAvailable" = false AND ("StockMode" = 0 OR "StockRemaining" > 0);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CashAdjustments");

            migrationBuilder.DropTable(
                name: "CashShiftMethodCounts");

            migrationBuilder.DropTable(
                name: "CashShiftRevisions");

            migrationBuilder.DropTable(
                name: "KitchenOrderAmendments");

            migrationBuilder.DropTable(
                name: "KitchenVoidTickets");

            migrationBuilder.DropCheckConstraint(
                name: "CK_StockMovements_Type",
                table: "StockMovements");

            migrationBuilder.DropCheckConstraint(
                name: "CK_PrintLogs_DocumentType",
                table: "PrintLogs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_DocumentTemplates_DocumentType",
                table: "DocumentTemplates");

            migrationBuilder.DropColumn(
                name: "IsAutoPrint",
                table: "PrintLogs");

            migrationBuilder.DropColumn(
                name: "OriginalFlag",
                table: "PrintLogs");

            migrationBuilder.DropColumn(
                name: "IsReversal",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "ReceiptPrintStatus",
                table: "Payments");

            migrationBuilder.DropColumn(
                name: "Verification",
                table: "PaymentMethods");

            migrationBuilder.DropColumn(
                name: "ManuallyUnavailable",
                table: "MenuItems");

            migrationBuilder.DropColumn(
                name: "RequiresPreparation",
                table: "MenuItems");

            migrationBuilder.DropColumn(
                name: "StockUnitsPerPortion",
                table: "MenuItemPortions");

            migrationBuilder.DropColumn(
                name: "ChairsLabelAtCreate",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "CollectedBy",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "LastRecallReason",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "LastRecalledAt",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "RecallCount",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "TableLabelAtCreate",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "UncollectedNotifiedAt",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "WaiterNameAtCreate",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "ClosingSnapshotJson",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "ReopenCount",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "SellerSnapshotJson",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "SplitOriginalGrandTotal",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "HsnSac",
                table: "BillItems");

            migrationBuilder.DropColumn(
                name: "ItemDiscountAmount",
                table: "BillItems");

            migrationBuilder.DropColumn(
                name: "ItemDiscountReason",
                table: "BillItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_StockMovements_Type",
                table: "StockMovements",
                sql: "\"Type\" BETWEEN 1 AND 6");

            migrationBuilder.AddCheckConstraint(
                name: "CK_PrintLogs_DocumentType",
                table: "PrintLogs",
                sql: "\"DocumentType\" IN (1, 2, 3)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_DocumentTemplates_DocumentType",
                table: "DocumentTemplates",
                sql: "\"DocumentType\" IN (1, 2, 3)");
        }
    }
}
