using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase39_ChairLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Tables_Status",
                table: "Tables");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Chairs_Status",
                table: "Chairs");

            migrationBuilder.AddColumn<DateTime>(
                name: "HoldExpiresAtUtc",
                table: "OrderChairs",
                type: "timestamp(3) with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReleaseReason",
                table: "OrderChairs",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsActive",
                table: "Chairs",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tables_Status",
                table: "Tables",
                sql: "\"Status\" IN (1, 2, 3, 4, 5, 6, 7, 8)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_OrderChairs_ReleaseReason",
                table: "OrderChairs",
                sql: "\"ReleaseReason\" IS NULL OR \"ReleaseReason\" IN (1, 2, 3, 4, 5, 6, 7)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Chairs_Status",
                table: "Chairs",
                sql: "\"Status\" IN (1, 2, 3, 4, 5, 6)");

            // FLR-003 repair: a chair marked Occupied or AwaitingBill that no active order owns (left behind by a same-table move)
            // can never be freed; return it to Free. Table status is re-derived the next time its groups change.
            migrationBuilder.Sql("""
                UPDATE "Chairs" c
                SET "Status" = 1
                WHERE c."Status" IN (2, 3)
                  AND NOT EXISTS (SELECT 1 FROM "OrderChairs" oc WHERE oc."ChairId" = c."Id" AND oc."IsActive");
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_Tables_Status",
                table: "Tables");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OrderChairs_ReleaseReason",
                table: "OrderChairs");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Chairs_Status",
                table: "Chairs");

            migrationBuilder.DropColumn(
                name: "HoldExpiresAtUtc",
                table: "OrderChairs");

            migrationBuilder.DropColumn(
                name: "ReleaseReason",
                table: "OrderChairs");

            migrationBuilder.DropColumn(
                name: "IsActive",
                table: "Chairs");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Tables_Status",
                table: "Tables",
                sql: "\"Status\" IN (1, 2, 3, 4, 5, 6, 7)");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Chairs_Status",
                table: "Chairs",
                sql: "\"Status\" IN (1, 2, 3, 4, 5)");
        }
    }
}
