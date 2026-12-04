using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase41_ServingTable : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ServingTableCode",
                table: "OrderItems",
                type: "character varying(10)",
                maxLength: 10,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ServingTableId",
                table: "OrderItems",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_OrderItems_ServingTableId",
                table: "OrderItems",
                column: "ServingTableId");

            migrationBuilder.AddForeignKey(
                name: "FK_OrderItems_Tables_ServingTableId",
                table: "OrderItems",
                column: "ServingTableId",
                principalTable: "Tables",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_OrderItems_Tables_ServingTableId",
                table: "OrderItems");

            migrationBuilder.DropIndex(
                name: "IX_OrderItems_ServingTableId",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "ServingTableCode",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "ServingTableId",
                table: "OrderItems");
        }
    }
}
