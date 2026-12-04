using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase41_Consolidations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "ConsolidatedIntoOrderId",
                table: "Orders",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "OrderConsolidations",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SourceOrderId = table.Column<int>(type: "integer", nullable: false),
                    TargetOrderId = table.Column<int>(type: "integer", nullable: false),
                    ByUserId = table.Column<int>(type: "integer", nullable: false),
                    Reason = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    ItemsMoved = table.Column<int>(type: "integer", nullable: false),
                    TicketsMoved = table.Column<int>(type: "integer", nullable: false),
                    AtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OrderConsolidations", x => x.Id);
                    table.ForeignKey(
                        name: "FK_OrderConsolidations_Orders_SourceOrderId",
                        column: x => x.SourceOrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_OrderConsolidations_Orders_TargetOrderId",
                        column: x => x.TargetOrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_ConsolidatedIntoOrderId",
                table: "Orders",
                column: "ConsolidatedIntoOrderId",
                filter: "\"ConsolidatedIntoOrderId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OrderConsolidations_SourceOrderId",
                table: "OrderConsolidations",
                column: "SourceOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_OrderConsolidations_TargetOrderId",
                table: "OrderConsolidations",
                column: "TargetOrderId");

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_Orders_ConsolidatedIntoOrderId",
                table: "Orders",
                column: "ConsolidatedIntoOrderId",
                principalTable: "Orders",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Orders_Orders_ConsolidatedIntoOrderId",
                table: "Orders");

            migrationBuilder.DropTable(
                name: "OrderConsolidations");

            migrationBuilder.DropIndex(
                name: "IX_Orders_ConsolidatedIntoOrderId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "ConsolidatedIntoOrderId",
                table: "Orders");
        }
    }
}
