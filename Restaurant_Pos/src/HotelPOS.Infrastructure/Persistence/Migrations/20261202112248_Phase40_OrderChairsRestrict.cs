using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase40_OrderChairsRestrict : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderChairs_Chairs_ChairId",
                table: "OrderChairs");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderChairs_Chairs_ChairId",
                table: "OrderChairs",
                column: "ChairId",
                principalTable: "Chairs",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderChairs_Chairs_ChairId",
                table: "OrderChairs");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderChairs_Chairs_ChairId",
                table: "OrderChairs",
                column: "ChairId",
                principalTable: "Chairs",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
