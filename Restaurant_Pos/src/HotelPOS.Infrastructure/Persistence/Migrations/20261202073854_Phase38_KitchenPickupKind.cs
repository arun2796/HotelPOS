using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase38_KitchenPickupKind : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PickupKind",
                table: "KitchenOrders",
                type: "integer",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_KitchenOrders_PickupKind",
                table: "KitchenOrders",
                sql: "\"PickupKind\" IS NULL OR \"PickupKind\" IN (1, 2, 3, 4)");

            // Completed tickets before this migration: a waiter or manager completed it -> WaiterPickup, anyone else (the payment
            // close, a cashier or admin bulk serve) -> SettledHandover. Cancelled and open tickets stay null.
            migrationBuilder.Sql("""
                UPDATE "KitchenOrders" k
                SET "PickupKind" = CASE WHEN EXISTS (
                    SELECT 1 FROM "UserRoles" ur JOIN "Roles" r ON r."Id" = ur."RoleId"
                    WHERE ur."UserId" = k."CompletedBy" AND r."Name" IN ('Waiter', 'Manager')) THEN 1 ELSE 3 END
                WHERE k."Status" = 5;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_KitchenOrders_PickupKind",
                table: "KitchenOrders");

            migrationBuilder.DropColumn(
                name: "PickupKind",
                table: "KitchenOrders");
        }
    }
}
