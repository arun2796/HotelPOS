using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase35_TableBillLetterChairSeating : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Orders" ADD COLUMN IF NOT EXISTS "BillLetter" character varying(2);

                -- Backfill BillLetter from legacy SeatCode (e.g. '01A' -> 'A') on historical/open orders without conflicts.
                WITH seat_letters AS (
                    SELECT DISTINCT ON (oi."OrderId")
                        oi."OrderId",
                        UPPER(RIGHT(TRIM(oi."SeatCode"), 1)) AS letter
                    FROM "OrderItems" oi
                    WHERE oi."SeatCode" IS NOT NULL
                      AND TRIM(oi."SeatCode") ~ '[A-Za-z]$'
                    ORDER BY oi."OrderId", oi."Id"
                )
                UPDATE "Orders" o
                SET "BillLetter" = sl.letter
                FROM seat_letters sl
                WHERE o."Id" = sl."OrderId"
                  AND o."BillLetter" IS NULL
                  AND o."TableId" IS NOT NULL
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "Orders" existing
                      WHERE existing."Id" <> o."Id"
                        AND existing."TableId" = o."TableId"
                        AND existing."BillLetter" = sl.letter
                        AND existing."Status" NOT IN (9, 10, 11)
                        AND o."Status" NOT IN (9, 10, 11)
                  );

                -- Ensure every open dine-in order has a BillLetter (A, B, C...) on its table.
                DO $$
                DECLARE
                    rec RECORD;
                    idx INT;
                    candidate TEXT;
                BEGIN
                    FOR rec IN
                        SELECT o."Id", o."TableId"
                        FROM "Orders" o
                        WHERE o."TableId" IS NOT NULL
                          AND o."BillLetter" IS NULL
                          AND o."Status" NOT IN (9, 10, 11)
                        ORDER BY o."Id"
                    LOOP
                        FOR idx IN 0..25 LOOP
                            candidate := CHR(65 + idx);
                            IF NOT EXISTS (
                                SELECT 1 FROM "Orders" e
                                WHERE e."TableId" = rec."TableId"
                                  AND e."BillLetter" = candidate
                                  AND e."Status" NOT IN (9, 10, 11)
                            ) THEN
                                UPDATE "Orders" SET "BillLetter" = candidate WHERE "Id" = rec."Id";
                                EXIT;
                            END IF;
                        END LOOP;
                    END LOOP;
                END $$;

                -- Backfill OrderChairs for open orders that had legacy SeatCodes (A->1, B->2, ...) without active chairs yet.
                INSERT INTO "OrderChairs" ("OrderId", "ChairId", "IsActive", "AssignedAtUtc")
                SELECT DISTINCT
                    o."Id",
                    c."Id",
                    TRUE,
                    NOW() AT TIME ZONE 'UTC'
                FROM "Orders" o
                JOIN "Chairs" c ON c."TableId" = o."TableId"
                JOIN "OrderItems" oi ON oi."OrderId" = o."Id"
                WHERE o."TableId" IS NOT NULL
                  AND o."Status" NOT IN (9, 10, 11)
                  AND oi."SeatCode" IS NOT NULL
                  AND TRIM(oi."SeatCode") ~ '[A-Za-z]$'
                  AND c."Number" = (ASCII(UPPER(RIGHT(TRIM(oi."SeatCode"), 1))) - 64)
                  AND NOT EXISTS (
                      SELECT 1 FROM "OrderChairs" oc WHERE oc."ChairId" = c."Id" AND oc."IsActive" = TRUE
                  );

                UPDATE "Chairs" c
                SET "Status" = 2
                FROM "OrderChairs" oc
                WHERE oc."ChairId" = c."Id"
                  AND oc."IsActive" = TRUE
                  AND c."Status" = 1;

                CREATE UNIQUE INDEX IF NOT EXISTS "IX_Orders_TableId_BillLetter_Active"
                ON "Orders" ("TableId", "BillLetter")
                WHERE "TableId" IS NOT NULL AND "BillLetter" IS NOT NULL AND "Status" NOT IN (9, 10, 11);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Orders_TableId_BillLetter_Active",
                table: "Orders");

            migrationBuilder.DropColumn(
                name: "BillLetter",
                table: "Orders");
        }
    }
}
