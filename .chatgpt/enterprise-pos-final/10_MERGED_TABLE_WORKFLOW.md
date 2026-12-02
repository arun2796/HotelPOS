# 10 Merged Table Workflow (final rules, Phase 5, 2026-12-02)

Written at the Phase 5 gate from the code on branch `feature/enterprise-restaurant-pos-final`. Requirements MT1-MT9 are in 04; the audit that
led to this design is 09 (section d); decisions BD-03, BD-27, BD-28 are in 38; the API surface is in 28 ("Phase 5"); scenario proof is in 08
(S-MERGE-01..13).

## 1. The model in one paragraph
Tables that are joined for one party form a **TableGroup** (`Domain/Floor/TableGroup.cs`). The group has one **primary table** (it carries the
party order and bill) and any number of **member tables**. Every table stays a physical table: its own number, capacity, chairs, position on
the map and occupied count. A table is in **at most one open group**, as primary or as member (unique index
`IX_TableGroupMembers_TableId_Active`), which rules out cycles and double joins structurally. The group has **one shared order**
(`TableGroups.PrimaryOrderId`, `Orders.TableGroupId`); its chairs may sit on any table of the group and are named by their table
(`T01-C1`, `T02-C6`). `Tables.MergedIntoTableId` and the `TableJoins` rows are still written by the group commands for older readers (one release).

## 2. Who may join what (all in `TableGroup.Join/Open`, nowhere else)
| Table asked to join | Answer |
|---|---|
| free, active, no chairs in use, no booking within 60 minutes | joined |
| already a member of this group | quiet success (idempotent) |
| member or primary of another group, seated without an order, chairs in use | 409 `TABLE_HAS_OTHER_GUESTS` |
| has an active order of its own, or the primary has two or more bills | 409 `TABLE_GROUP_HAS_SEPARATE_ORDER` (combine the orders first, section 6) |
| booking within the window | 409 `TABLE_RESERVED_SOON`; a manager (`tables.manage`) may pass `overrideReservation` |
| out of service, cleaning, inactive | 409 `TABLE_NOT_AVAILABLE` |
| bill requested or paid party (primary: paid, still seated) | 409 `INVALID_STATE_TRANSITION` |
Two terminals joining the same table at once: the tables are locked in id order, the second sees the committed group and gets
`TABLE_HAS_OTHER_GUESTS`; the unique index is the last guard.

## 3. One order, chairs on every table
- The party order is created on the primary table. Opening a member table (`GET api/tables/{id}`) shows the party order (same privacy
  masking as any table); creating an order on a member is refused with the summary of the party order and never starts a second one.
- Chairs: `ChairIds` (any table of the group), `ChairRefs` (`T02`, 1) or the old bare `ChairNumbers` (always the primary table). Without
  chairs the party takes the lowest free chairs of the primary table first, then of each member, one per guest (10 guests on T01 4 + T02 6).
  A chair of a table outside the group is refused.
- A dish may name the table it is **served at** (`ServingTableId`); one KOT per batch and station either way, listed under `SERVE AT T01 / T02`.

## 4. Life cycle of the group
```
 (join) ──► Active ──[all chairs of all tables released AND primary table Available]──► Closed   (BD-03)
              │  ▲
   remove last companion ───────────────────────────────────────────────────────────► Closed
```
- Paying keeps the party seated: every chair of every table becomes `PaidSeated`; the group stays Active.
- `Mark departed` (or the sweep after `Floor.PaidSeatedReleaseMinutes`), cancel and void release the chairs of all tables; with
  `Floor.CleaningRequired` the group ends only when the chairs of every table are marked clean.
- Closing frees every member table (`MergedIntoTableId` cleared, status Available) and raises `TableGroupChanged{Active=false}`.
- A member may leave early only when no guest sits on its chairs (`RemoveTableFromGroup`, legacy `unmerge`/`unjoin`): release the chairs first.
- A party holding chairs on member tables is **not moved** to another table (`MoveOrder`): release those chairs first.

## 5. What the screens show (MT3)
Each joined table keeps its own tile with its own capacity and occupied count, plus a badge "G3 · #1001 · with T02" (`TableDto.JoinBadgeText`)
on Android (card, plan title) and Desktop (map tile, details). The whole party and the amount appear on the primary details only; the floor
summary counts the order once. `TableGroupChanged` (no order id, FLR-025) makes the clients reload.

## 6. Putting orders together (MT7, BD-27)
`GET api/orders/consolidation-preview` then `POST api/orders/consolidate` (target, sources, versions, reason). Allowed for orders the caller may
change (own, or a manager), nothing billed or paid, no drafts. Lines (batch kept), tickets (numbers kept) and chairs move; no stock call; each
source stays on record, cancelled, `ConsolidatedIntoOrderId` set, one `OrderConsolidations` row. `POST api/orders/merge` is a deprecated
wrapper (410 one release later). The order split no longer has an equal share mode (BD-28): the equal split lives on the bill.

## 7. Known limits (not done in Phase 5)
- The Android order builder shows only the primary table chairs (no item chair tags on a member table).
- The cancellations report lists chair numbers without their table for a group.
- Legacy `SeatCode` ("T04A+B") seat groups still work and are separate from chairs.
- Backfill SQL (`TableGroupBackfill`, `ShareLineBackfill`) ran on empty tables and seeded rows only: verify on a copy of a real database (Phase 21).
- No device, screenshot or live multi-terminal check of the new screens (view-model and bUnit tests only).
