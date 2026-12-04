using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase41_TableGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "TableGroupId",
                table: "Orders",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TableGroups",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    PrimaryTableId = table.Column<int>(type: "integer", nullable: false),
                    PrimaryOrderId = table.Column<int>(type: "integer", nullable: true),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    OpenedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableGroups", x => x.Id);
                    table.CheckConstraint("CK_TableGroups_Status", "\"Status\" IN (1, 2)");
                    table.ForeignKey(
                        name: "FK_TableGroups_Orders_PrimaryOrderId",
                        column: x => x.PrimaryOrderId,
                        principalTable: "Orders",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableGroups_Tables_PrimaryTableId",
                        column: x => x.PrimaryTableId,
                        principalTable: "Tables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableGroupMembers",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    TableGroupId = table.Column<int>(type: "integer", nullable: false),
                    TableId = table.Column<int>(type: "integer", nullable: false),
                    IsPrimary = table.Column<bool>(type: "boolean", nullable: false),
                    JoinedAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    LeftAtUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableGroupMembers", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TableGroupMembers_TableGroups_TableGroupId",
                        column: x => x.TableGroupId,
                        principalTable: "TableGroups",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_TableGroupMembers_Tables_TableId",
                        column: x => x.TableId,
                        principalTable: "Tables",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Orders_TableGroupId",
                table: "Orders",
                column: "TableGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_TableGroupMembers_TableGroupId",
                table: "TableGroupMembers",
                column: "TableGroupId");

            migrationBuilder.CreateIndex(
                name: "IX_TableGroupMembers_TableId_Active",
                table: "TableGroupMembers",
                column: "TableId",
                unique: true,
                filter: "\"LeftAtUtc\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_TableGroups_PrimaryOrderId",
                table: "TableGroups",
                column: "PrimaryOrderId");

            migrationBuilder.CreateIndex(
                name: "IX_TableGroups_PrimaryTableId_Active",
                table: "TableGroups",
                column: "PrimaryTableId",
                unique: true,
                filter: "\"Status\" = 1");

            migrationBuilder.AddForeignKey(
                name: "FK_Orders_TableGroups_TableGroupId",
                table: "Orders",
                column: "TableGroupId",
                principalTable: "TableGroups",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // Every merge that exists today becomes a group (idempotent; see TableGroupBackfill).
            migrationBuilder.Sql(TableGroupBackfill.Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Orders_TableGroups_TableGroupId",
                table: "Orders");

            migrationBuilder.DropTable(
                name: "TableGroupMembers");

            migrationBuilder.DropTable(
                name: "TableGroups");

            migrationBuilder.DropIndex(
                name: "IX_Orders_TableGroupId",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "TableGroupId",
                table: "Orders");
        }
    }
}
