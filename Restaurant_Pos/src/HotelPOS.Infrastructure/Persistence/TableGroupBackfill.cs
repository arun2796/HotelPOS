namespace HotelPOS.Infrastructure.Persistence;

// Phase41_TableGroups backfill (09 section d): the merges that exist today (Tables.MergedIntoTableId, plus the TableJoins rows of the
// old join command) become table groups. The script is idempotent, so a second run adds nothing, and it guesses nothing: a group
// gets its shared order only when its primary table has exactly one active order. UnresolvedSql lists what a person must look at.
// Only ever run on empty tables so far (migration test) and on seeded legacy rows (TableGroupPersistenceTests); Phase 21 repeats it
// on a copy of a real database.
public static class TableGroupBackfill
{
    private const string Inactive = "9, 10, 11"; // OrderStatus Paid, Completed, Cancelled

    public const string Sql = $"""
        INSERT INTO "TableGroups" ("PrimaryTableId", "PrimaryOrderId", "Status", "OpenedAtUtc", "CreatedAt")
        SELECT p."Id", NULL, 1,
               COALESCE((SELECT MIN(j."JoinedAtUtc") FROM "TableJoins" j WHERE j."IsActive" AND j."PrimaryTableId" = p."Id"), now()),
               now()
        FROM "Tables" p
        WHERE EXISTS (SELECT 1 FROM "Tables" c WHERE c."MergedIntoTableId" = p."Id")
          AND NOT EXISTS (SELECT 1 FROM "TableGroups" g WHERE g."PrimaryTableId" = p."Id" AND g."Status" = 1);

        INSERT INTO "TableGroupMembers" ("TableGroupId", "TableId", "IsPrimary", "JoinedAtUtc", "CreatedAt")
        SELECT g."Id", g."PrimaryTableId", TRUE, g."OpenedAtUtc", now()
        FROM "TableGroups" g
        WHERE g."Status" = 1
          AND NOT EXISTS (SELECT 1 FROM "TableGroupMembers" m WHERE m."TableId" = g."PrimaryTableId" AND m."LeftAtUtc" IS NULL);

        INSERT INTO "TableGroupMembers" ("TableGroupId", "TableId", "IsPrimary", "JoinedAtUtc", "CreatedAt")
        SELECT g."Id", c."Id", FALSE, g."OpenedAtUtc", now()
        FROM "Tables" c
        JOIN "TableGroups" g ON g."PrimaryTableId" = c."MergedIntoTableId" AND g."Status" = 1
        WHERE NOT EXISTS (SELECT 1 FROM "TableGroupMembers" m WHERE m."TableId" = c."Id" AND m."LeftAtUtc" IS NULL);

        UPDATE "TableGroups" g
        SET "PrimaryOrderId" = o."Id"
        FROM "Orders" o
        WHERE g."Status" = 1 AND g."PrimaryOrderId" IS NULL
          AND o."TableId" = g."PrimaryTableId" AND o."Status" NOT IN ({Inactive})
          AND (SELECT COUNT(*) FROM "Orders" o2 WHERE o2."TableId" = g."PrimaryTableId" AND o2."Status" NOT IN ({Inactive})) = 1;

        UPDATE "Orders" o
        SET "TableGroupId" = g."Id"
        FROM "TableGroups" g
        WHERE g."PrimaryOrderId" = o."Id" AND o."TableGroupId" IS NULL;

        UPDATE "TableJoins" j
        SET "IsActive" = FALSE, "UnjoinedAtUtc" = now()
        WHERE j."IsActive"
          AND NOT EXISTS (SELECT 1 FROM "Tables" c WHERE c."MergedIntoTableId" = j."PrimaryTableId");
        """;

    // reason, table id, detail
    public const string UnresolvedSql = $"""
        SELECT 'MULTIPLE_ACTIVE_ORDERS' AS "Reason", g."PrimaryTableId" AS "TableId",
               COUNT(*)::text || ' active orders on the primary table: the shared order of the group was not guessed' AS "Detail"
        FROM "TableGroups" g
        JOIN "Orders" o ON o."TableId" = g."PrimaryTableId" AND o."Status" NOT IN ({Inactive})
        WHERE g."Status" = 1
        GROUP BY g."PrimaryTableId"
        HAVING COUNT(*) > 1
        UNION ALL
        SELECT 'COMPANION_NOT_GROUPED', c."Id", 'merged into table ' || c."MergedIntoTableId"::text || ' but has no open membership'
        FROM "Tables" c
        WHERE c."MergedIntoTableId" IS NOT NULL
          AND NOT EXISTS (SELECT 1 FROM "TableGroupMembers" m WHERE m."TableId" = c."Id" AND m."LeftAtUtc" IS NULL)
        UNION ALL
        SELECT 'ORDER_WITHOUT_GROUP', o."Id", 'active order on primary table ' || g."PrimaryTableId"::text || ' is not attached to the group'
        FROM "TableGroups" g
        JOIN "Orders" o ON o."TableId" = g."PrimaryTableId" AND o."Status" NOT IN ({Inactive}) AND o."TableGroupId" IS NULL
        WHERE g."Status" = 1 AND g."PrimaryOrderId" IS NOT NULL AND g."PrimaryOrderId" <> o."Id";
        """;
}
