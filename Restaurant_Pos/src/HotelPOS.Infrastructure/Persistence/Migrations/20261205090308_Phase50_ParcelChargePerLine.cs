using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase50_ParcelChargePerLine : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_KitchenOrders_PickupKind",
                table: "KitchenOrders");

            migrationBuilder.AddColumn<bool>(
                name: "PackagingPerLine",
                table: "OrderItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "PackagingPerLine",
                table: "BillItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddCheckConstraint(
                name: "CK_KitchenOrders_PickupKind",
                table: "KitchenOrders",
                sql: "\"PickupKind\" IS NULL OR \"PickupKind\" IN (1, 2, 3, 4, 5)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_KitchenOrders_PickupKind",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "PackagingPerLine",
                table: "OrderItems");

            migrationBuilder.DropColumn(
                name: "PackagingPerLine",
                table: "BillItems");

            migrationBuilder.AddCheckConstraint(
                name: "CK_KitchenOrders_PickupKind",
                table: "KitchenOrders",
                sql: "\"PickupKind\" IS NULL OR \"PickupKind\" IN (1, 2, 3, 4)");
        }
    }
}
