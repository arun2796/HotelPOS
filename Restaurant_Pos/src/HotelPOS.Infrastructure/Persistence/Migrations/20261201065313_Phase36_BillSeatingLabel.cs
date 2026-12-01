using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HotelPOS.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Phase36_BillSeatingLabel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                ALTER TABLE "Bills" ADD COLUMN IF NOT EXISTS "BillLetter" character varying(2);
                ALTER TABLE "Bills" ADD COLUMN IF NOT EXISTS "ChairNumbersCsv" character varying(64);
                ALTER TABLE "Bills" ADD COLUMN IF NOT EXISTS "SeatingLabelSnapshot" character varying(100);

                WITH order_chairs AS (
                    SELECT oc."OrderId",
                           STRING_AGG(DISTINCT c."Number"::text, ',' ORDER BY c."Number"::text) AS csv
                    FROM "OrderChairs" oc
                    JOIN "Chairs" c ON c."Id" = oc."ChairId"
                    GROUP BY oc."OrderId"
                )
                UPDATE "Bills" b
                SET "BillLetter" = COALESCE(b."BillLetter", o."BillLetter"),
                    "ChairNumbersCsv" = COALESCE(b."ChairNumbersCsv", oc.csv),
                    "SeatingLabelSnapshot" = COALESCE(
                        b."SeatingLabelSnapshot",
                        CASE
                            WHEN o."OrderType" = 1 AND NULLIF(TRIM(b."TableCode"), '') IS NOT NULL THEN
                                CONCAT_WS(' - ',
                                    'Table ' || REGEXP_REPLACE(TRIM(b."TableCode"), '\s*\([^)]*\)$', ''),
                                    CASE WHEN NULLIF(TRIM(o."BillLetter"), '') IS NOT NULL THEN 'Bill ' || UPPER(TRIM(o."BillLetter")) END,
                                    CASE WHEN NULLIF(TRIM(oc.csv), '') IS NOT NULL THEN 'Chairs ' || oc.csv END
                                )
                            ELSE NULL
                        END
                    )
                FROM "Orders" o
                LEFT JOIN order_chairs oc ON oc."OrderId" = o."Id"
                WHERE b."OrderId" = o."Id"
                  AND b."SeatingLabelSnapshot" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BillLetter",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "ChairNumbersCsv",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "SeatingLabelSnapshot",
                table: "Bills");
        }
    }
}
