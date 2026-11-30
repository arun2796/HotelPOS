using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase33_BillRequestKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RequestKey",
                table: "Bills",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "RequestSplitBySeat",
                table: "Bills",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsParcel",
                table: "BillItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "ModifiersSummary",
                table: "BillItems",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "PackagingCharge",
                table: "BillItems",
                type: "numeric(18,2)",
                precision: 18,
                scale: 2,
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.CreateIndex(
                name: "IX_Bills_RequestKey",
                table: "Bills",
                column: "RequestKey",
                unique: true,
                filter: "\"RequestKey\" IS NOT NULL AND \"SplitIndex\" = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Bills_RequestKey",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "RequestKey",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "RequestSplitBySeat",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "IsParcel",
                table: "BillItems");

            migrationBuilder.DropColumn(
                name: "ModifiersSummary",
                table: "BillItems");

            migrationBuilder.DropColumn(
                name: "PackagingCharge",
                table: "BillItems");
        }
    }
}
