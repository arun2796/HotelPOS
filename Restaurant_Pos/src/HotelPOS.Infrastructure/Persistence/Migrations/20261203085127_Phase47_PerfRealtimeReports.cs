using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase47_PerfRealtimeReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReprintReason",
                table: "PrintLogs",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_KitchenOrders_Status_CreatedAt",
                table: "KitchenOrders",
                columns: new[] { "Status", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Bills_FinalizedAt",
                table: "Bills",
                column: "FinalizedAt");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_KitchenOrders_Status_CreatedAt",
                table: "KitchenOrders");

            migrationBuilder.DropIndex(
                name: "IX_Bills_FinalizedAt",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "ReprintReason",
                table: "PrintLogs");
        }
    }
}
