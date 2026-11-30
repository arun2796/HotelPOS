using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase34_ShiftReconciliationAndTableChairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Reservations_Status",
                table: "Reservations");

            migrationBuilder.DropIndex(
                name: "IX_Orders_TableId_Active",
                table: "Orders");

            migrationBuilder.AddColumn<int>(
                name: "SortOrder",
                table: "Tables",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "ChairNumbersCsv",
                table: "Reservations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "LockedAtUtc",
                table: "Orders",
                type: "timestamp(3) with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LockedByUserId",
                table: "Orders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "LockedByWaiterName",
                table: "Orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ChairId",
                table: "OrderItems",
                type: "integer",
                nullable: true);

            migrationBuilder.Sql("""
                ALTER TABLE "CashShifts" ADD COLUMN IF NOT EXISTS "CardReconciledAmount" numeric(12,2);
                ALTER TABLE "CashShifts" ADD COLUMN IF NOT EXISTS "CardVariance" numeric(12,2);
                ALTER TABLE "CashShifts" ADD COLUMN IF NOT EXISTS "UpiReconciledAmount" numeric(12,2);
                ALTER TABLE "CashShifts" ADD COLUMN IF NOT EXISTS "UpiVariance" numeric(12,2);
                DELETE FROM "__EFMigrationsHistory" WHERE "MigrationId" LIKE '%_Phase34_ShiftReconciliation';
                """);

            migrationBuilder.CreateTable(
                name: "Chairs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TableId = table.Column<int>(type: "integer", nullable: false),
                    Number = table.Column<int>(type: "integer", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Chairs", x => x.Id);
                    table.CheckConstraint("CK_Chairs_Number", "\"Number\" >= 1");
                    table.CheckConstraint("CK_Chairs_Status", "\"Status\" IN (1, 2, 3, 4, 5)");
                    table.ForeignKey(
                        name: "FK_Chairs_Tables_TableId",
                        column: x => x.TableId,
                        principalTable: "Tables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "TableJoins",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PrimaryTableId = table.Column<int>(type: "integer", nullable: false),
                    ParentOrderId = table.Column<int>(type: "integer", nullable: true),
                    TableIdsCsv = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    JoinedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    UnjoinedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableJoins", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "WaitlistEntries",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    CustomerName = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CustomerPhone = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    GuestCount = table.Column<int>(type: "integer", nullable: false),
                    Notes = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    IsWaiting = table.Column<bool>(type: "boolean", nullable: false),
                    AssignedTableId = table.Column<int>(type: "integer", nullable: true),
                    SeatedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    CancelledAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WaitlistEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OrderChairs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    ChairId = table.Column<int>(type: "integer", nullable: false),
                    IsActive = table.Column<bool>(type: "boolean", nullable: false),
                    AssignedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    ReleasedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderChairs", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OrderChairs_Chairs_ChairId",
                        column: x => x.ChairId,
                        principalTable: "Chairs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_OrderChairs_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.AddCheckConstraint(
                name: "CK_Reservations_Status",
                table: "Reservations",
                sql: "\"Status\" IN (1, 2, 3, 4, 5)");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TableId_Active",
                table: "Orders",
                column: "TableId",
                filter: "\"TableId\" IS NOT NULL AND \"Status\" NOT IN (9, 10, 11)");

            migrationBuilder.CreateIndex(
                name: "IX_OrderItems_ChairId",
                table: "OrderItems",
                column: "ChairId");

            migrationBuilder.CreateIndex(
                name: "IX_Chairs_TableId_Number",
                table: "Chairs",
                columns: new[] { "TableId", "Number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderChairs_ChairId_Active",
                table: "OrderChairs",
                column: "ChairId",
                unique: true,
                filter: "\"IsActive\" = TRUE");

            migrationBuilder.CreateIndex(
                name: "IX_OrderChairs_OrderId",
                table: "OrderChairs",
                column: "OrderId");

            migrationBuilder.CreateIndex(
                name: "IX_TableJoins_PrimaryTableId_IsActive",
                table: "TableJoins",
                columns: new[] { "PrimaryTableId", "IsActive" });

            migrationBuilder.CreateIndex(
                name: "IX_WaitlistEntries_IsWaiting_CreatedAt",
                table: "WaitlistEntries",
                columns: new[] { "IsWaiting", "CreatedAt" });

            migrationBuilder.AddForeignKey(
                name: "FK_OrderItems_Chairs_ChairId",
                table: "OrderItems",
                column: "ChairId",
                principalTable: "Chairs",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);

            // HPOS-F007 backfill: create 1..Capacity chairs for all existing tables and preserve any open legacy seat-code orders.
            migrationBuilder.Sql(@"
                INSERT INTO ""Chairs"" (""TableId"", ""Number"", ""Status"", ""CreatedAt"")
                SELECT t.""Id"", g.n, 1, NOW()
                FROM ""Tables"" t
                CROSS JOIN LATERAL generate_series(1, GREATEST(t.""Capacity"", 1)) AS g(n)
                ON CONFLICT (""TableId"", ""Number"") DO NOTHING;

                UPDATE ""OrderItems"" oi
                SET ""ChairId"" = c.""Id""
                FROM ""Orders"" o
                JOIN ""Chairs"" c ON c.""TableId"" = o.""TableId""
                WHERE oi.""OrderId"" = o.""Id""
                  AND oi.""ChairId"" IS NULL
                  AND oi.""SeatCode"" IS NOT NULL
                  AND o.""TableId"" IS NOT NULL
                  AND length(regexp_replace(upper(oi.""SeatCode""), '^.*?([A-Z])(\+.*)?$', '\1')) = 1
                  AND c.""Number"" = (ascii(regexp_replace(upper(oi.""SeatCode""), '^.*?([A-Z])(\+.*)?$', '\1')) - ascii('A') + 1);

                INSERT INTO ""OrderChairs"" (""OrderId"", ""ChairId"", ""IsActive"", ""AssignedAtUtc"", ""CreatedAt"")
                SELECT DISTINCT oi.""OrderId"", oi.""ChairId"", TRUE, o.""CreatedAt"", NOW()
                FROM ""OrderItems"" oi
                JOIN ""Orders"" o ON o.""Id"" = oi.""OrderId""
                WHERE oi.""ChairId"" IS NOT NULL
                  AND o.""Status"" NOT IN (9, 10, 11)
                ON CONFLICT (""ChairId"") WHERE ""IsActive"" = TRUE DO NOTHING;

                UPDATE ""Chairs"" c
                SET ""Status"" = CASE WHEN o.""Status"" IN (7, 8) THEN 3 ELSE 2 END
                FROM ""OrderChairs"" oc
                JOIN ""Orders"" o ON o.""Id"" = oc.""OrderId""
                WHERE oc.""ChairId"" = c.""Id""
                  AND oc.""IsActive"" = TRUE;
            ");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderItems_Chairs_ChairId",
                table: "OrderItems");

            migrationBuilder.DropTable(
                name: "OrderChairs");

            migrationBuilder.DropTable(
                name: "TableJoins");

            migrationBuilder.DropTable(
                name: "WaitlistEntries");

            migrationBuilder.DropTable(
                name: "Chairs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Reservations_Status",
                table: "Reservations");

            migrationBuilder.DropIndex(
                name: "IX_Orders_TableId_Active",
                table: "Orders");

            migrationBuilder.DropIndex(
                name: "IX_OrderItems_ChairId",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "SortOrder",
                table: "Tables");

            migrationBuilder.DropColumn(
                name: "ChairNumbersCsv",
                table: "Reservations");

            migrationBuilder.DropColumn(
                name: "LockedAtUtc",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LockedByUserId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "LockedByWaiterName",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ChairId",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "CardReconciledAmount",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "CardVariance",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "UpiReconciledAmount",
                table: "CashShifts");

            migrationBuilder.DropColumn(
                name: "UpiVariance",
                table: "CashShifts");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Reservations_Status",
                table: "Reservations",
                sql: "\"Status\" IN (1, 2, 3, 4)");

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TableId_Active",
                table: "Orders",
                column: "TableId",
                unique: true,
                filter: "\"TableId\" IS NOT NULL AND \"Status\" NOT IN (9, 10, 11)");
        }
    }
}
