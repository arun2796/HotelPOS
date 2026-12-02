using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase37_OrderBatchKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "MergedFromOrderId",
                table: "KitchenOrders",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrderBatchKeys",
                columns: table => new
                {
                    IdempotencyKey = table.Column<Guid>(type: "uuid", nullable: false),
                    OrderId = table.Column<int>(type: "integer", nullable: false),
                    BatchNumber = table.Column<int>(type: "integer", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderBatchKeys", x => x.IdempotencyKey);
                    table.ForeignKey(
                        name: "FK_OrderBatchKeys_Orders_OrderId",
                        column: x => x.OrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrderBatchKeys_OrderId",
                table: "OrderBatchKeys",
                column: "OrderId");

            // Keep what the single-key column already remembers: the latest append key of every order that has one.
            migrationBuilder.Sql("""
                INSERT INTO "OrderBatchKeys" ("IdempotencyKey", "OrderId", "BatchNumber", "CreatedAtUtc")
                SELECT o."LastAppendKey", o."Id",
                       COALESCE((SELECT MAX(i."BatchNumber") FROM "OrderItems" i WHERE i."OrderId" = o."Id"), 1),
                       now()
                FROM "Orders" o
                WHERE o."LastAppendKey" IS NOT NULL
                ON CONFLICT ("IdempotencyKey") DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "OrderBatchKeys");

            migrationBuilder.DropColumn(
                name: "MergedFromOrderId",
                table: "KitchenOrders");
        }
    }
}
