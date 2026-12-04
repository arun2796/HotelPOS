using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase41_ShareLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsShareLine",
                table: "OrderItems",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            // The made-up lines the old equal split left behind (name pattern only); idempotent. Verify on a copy of a real database in Phase 21.
            migrationBuilder.Sql(ShareLineBackfill.Sql);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsShareLine",
                table: "OrderItems");
        }
    }
}

