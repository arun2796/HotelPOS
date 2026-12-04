using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase40_ReservationChairs : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReservationChairs",
                columns: table => new
                {
                    Id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    ReservationId = table.Column<int>(type: "integer", nullable: false),
                    ChairId = table.Column<int>(type: "integer", nullable: false),
                    StartTimeUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    EndTimeUtc = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    Status = table.Column<int>(type: "integer", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: false),
                    CreatedBy = table.Column<int>(type: "integer", nullable: true),
                    UpdatedAt = table.Column<DateTime>(type: "timestamp(3) with time zone", nullable: true),
                    UpdatedBy = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReservationChairs", x => x.Id);
                    table.CheckConstraint("CK_ReservationChairs_Status", "\"Status\" IN (1, 2, 3, 4, 5)");
                    table.ForeignKey(
                        name: "FK_ReservationChairs_Chairs_ChairId",
                        column: x => x.ChairId,
                        principalTable: "Chairs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ReservationChairs_Reservations_ReservationId",
                        column: x => x.ReservationId,
                        principalTable: "Reservations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReservationChairs_ChairId",
                table: "ReservationChairs",
                column: "ChairId");

            migrationBuilder.CreateIndex(
                name: "IX_ReservationChairs_ReservationId_ChairId",
                table: "ReservationChairs",
                columns: new[] { "ReservationId", "ChairId" },
                unique: true);

            // FLR-018: one chair, one Booked reservation at a time. The database refuses an overlap even when two bookings race.
            // btree_gist is a trusted extension (PostgreSQL 13+): the database owner may create it.
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS btree_gist;");
            migrationBuilder.Sql("""
                ALTER TABLE "ReservationChairs" ADD CONSTRAINT "EX_ReservationChairs_ChairId_Window"
                    EXCLUDE USING gist ("ChairId" WITH =, tstzrange("StartTimeUtc", "EndTimeUtc") WITH &&) WHERE ("Status" = 1);
                """);

            // One row per chair of every existing reservation (a booking that names no chairs holds all active chairs of its table).
            // Legacy double bookings (the old overlap check was racy) cannot all be kept: the earlier reservation keeps the chair, the later
            // one is left without a row for it. Ran on an empty database in tests; check on a copy of real data in Phase 21.
            migrationBuilder.Sql("""
                DO $$
                DECLARE r RECORD;
                BEGIN
                  FOR r IN
                    SELECT res."Id" AS rid, res."Status" AS st, res."StartTimeUtc" AS s, res."EndTimeUtc" AS e, ch."Id" AS cid
                    FROM "Reservations" res
                    JOIN "Chairs" ch ON ch."TableId" = res."TableId" AND ch."IsActive"
                    WHERE res."ChairNumbersCsv" IS NULL OR res."ChairNumbersCsv" = ''
                       OR ch."Number" = ANY (string_to_array(replace(res."ChairNumbersCsv", ' ', ''), ',')::int[])
                    ORDER BY res."Id", ch."Number"
                  LOOP
                    BEGIN
                      INSERT INTO "ReservationChairs" ("ReservationId", "ChairId", "StartTimeUtc", "EndTimeUtc", "Status", "CreatedAt")
                      VALUES (r.rid, r.cid, r.s, r.e, r.st, now());
                    EXCEPTION WHEN exclusion_violation THEN
                      NULL;
                    END;
                  END LOOP;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReservationChairs");
        }
    }
}
