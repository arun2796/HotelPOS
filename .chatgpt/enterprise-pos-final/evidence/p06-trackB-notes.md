# Phase 6 — Track B (client drafts): notes for the merge step

Branch `feature/p06-track-b` (worktree `HotelPOS-wt-B`), started at `62d8cc1` (end of Phase 5). Not pushed. Docs 03, 28, 31, 32, 33, 39 and 07 were
deliberately not edited; this file carries what they need.

## Commits

| Task | Commit | Subject |
|---|---|---|
| 1 | `c838c92` | per-customer, per-user draft identity (DRF-001/004/007, RT-010) |
| 2 | `4958336` | stale drafts never reach a new party (DRF-005) |
| 3 (client part) | `cb8c3f1` | hold and send have their own keys; pending sends are first-class (RT-002, DRF-006) |
| 5 | `bc1fa16` | held orders are edited with ReplaceItems and sent with Submit on the phone (DRF-003, ORD-003) |
| docs | this file | evidence note |

## Issue register rows (for 03)

| ID | Result | Notes |
|---|---|---|
| DRF-001 | Fixed | Android and desktop: key = user + kind + table / bill letter / order / local id. Two takeaways, two delivery, two bills on one table, two orders being added to never share a slot. |
| DRF-004 | Fixed | The user id is the first part of every key and every list prefix (`7.` never matches `71.`). Sign-out keeps the drafts (see ruling R3). |
| DRF-005 | Fixed | `TableDto.OccupancyStamp`; stale new-order drafts are asked about (Android panel, desktop dialog), never auto-restored. |
| DRF-006 | Fixed | Unsent / Waiting for confirmation / Failed (with the server's message) in the builder and in a draft list on both clients; Retry (same key, same body) and Check status. |
| DRF-007 | Fixed | The builder reads the table (and the order it resolves to) before it reads the draft; the append draft is saved and found under the same order key. |
| RT-002 | Fixed | A pending operation has a kind (Send / Hold); a Send after an unknown Hold looks the hold up and submits the held order once, or uses a new key if the server never saw it. |
| RT-010 | Fixed | Order type, bill letter, chairs, delivery customer / address / notes are in the draft. |
| DRF-003 / ORD-003 | Fixed (clients) | Android builder: a server draft is loaded, saved with `PUT /items` and sent with `POST /submit`, never Append. Desktop did this already (EditDraft); now pinned by tests. |
| ORD-009 | Open (Track A) | The client sends no Idempotency-Key on `/orders/{id}/submit`; the draft guard keeps it safe. Once Track A adds `[Idempotent]`, pass a key in `WaiterApi.SubmitOrderAsync` and `IOrdersApi.SubmitAsync`. |
| ORD-010 | Open (merge step) | `AppendConflictDto` and the "Review & resend" flow are deferred (depends on Track A's contract). The client already keeps the cart, spends the key and shows the conflict as the draft's Failed message. |

## Rulings

- **R1 Bill letter in the draft key is the explicit pick.** A second party at a table whose letter was not picked gets the next letter not used by a
  local draft of that table (`ResolveDineInDraftAsync`); chairs that are already in a draft resume that draft. *Why:* an unsent draft is unknown to
  the server, so "first free letter" is A for both parties. *Cost if wrong:* that letter may be taken on the server by send time; the server refuses and
  the waiter picks another in the chair picker.
- **R2 Old drafts move to whichever user reads first** (`hotelpos.draft.<n>` on Android, `table-<n>.json` on desktop), marked `NeedsReview`
  ("Recovered draft — check before sending"; cleared when the waiter changes the items or sends). *Why:* the old format had no user. *Cost if wrong:* a
  draft of a previous user appears for the next one, once, with the review notice. An unconfirmed send keeps its key and request.
- **R3 Sign-out does not delete drafts; scoping hides them** (plan text said `ClearUserAsync` on sign-out, DRF-004 said hide). Not implemented as a method.
  *Cost if wrong:* a shared phone keeps user A's unsent carts until A signs in again; nobody else can see them.
- **R4 OccupancyStamp is computed in `TableMapping` from `Table.OccupiedAt` / `UpdatedAt`**, not from a new query or column (no migration): `o<ticks>` while the
  table is occupied (stable while more groups sit and leave), `f<ticks>` while free (changes when the last party leaves). *Cost if wrong:* editing a free
  table (rename, capacity) changes the free stamp and a draft for it is asked about once; one line to replace with a server value later.
- **R5 A draft with an unconfirmed send is never "stale"**, and append drafts are not judged: the first may already be in the kitchen, the second is tied to an order id.
- **R6 One pending operation per draft** (key + exact request + kind). Android locks the cart while it waits (as in 2B). Desktop does not lock: if the items
  changed since an unconfirmed send it looks the key up; found -> treated as received (edits made after it are not part of that order), not found -> new key. *Cost if
  wrong:* a waiter who edits a cart after an unconfirmed send that did reach the kitchen loses those edits (the order number is shown).
- **R7 Desktop "New takeaway / delivery" always opens an empty builder** (fresh draft id); earlier ones are resumed from the new draft list on the Orders
  screen. Android: "Drafts on this phone" at the top of My orders.
- **R8 `DraftKind.DineInAppend` is used for every append and for held-order edits** (kind list in the plan has four values); tableless appends have `TableId = null`.
- **R9 A hold lookup that answers "not found" means the server never saw it** (same rule as the 2B by-key lookup); transient answers keep everything.
- **R10 A local draft for an order whose held/sent state has since changed is dropped with a notice** (its items cannot be told apart from what is on the order;
  sending would duplicate). Also covers pre-Phase 6 drafts left over from the old append-a-draft behaviour. *Cost if wrong:* those unsent items must be typed again.

## 28 changelog entries

**Contracts (additive, no endpoint change, no migration)**
- New namespace `HotelPOS.Contracts.Drafts`: `DraftKind`, `DraftKey` (`StorageId`, factories, `FromLegacy`), `DraftState`, `DraftSummary`, `DraftTerms`, `PendingSendKind`, `DraftRecoveryResult`, `DraftRecoveryOutcome`.
- `TableDto.OccupancyStamp` (string, default empty): additive JSON field; clients treat empty as "unknown".
- Existing endpoints used by the clients for the first time: `GET api/orders/by-key/{key}` (desktop), `PUT api/orders/{id}/items` and `POST api/orders/{id}/submit` (Android builder). No server change.

**Local storage (clients)**
- Android `IBrowserStorage`: new keys `hotelpos.draft2.<DraftKey.StorageId>` (`<user>.<Kind>.<tableId>.<groupId>.<letter>.<orderId>.<localId:N>`); `WebDraft` gains `Key, TableCode, OrderNumber, OrderType, BillLetter, ChairIds, CustomerName, CustomerPhone, DeliveryAddress, DeliveryNotes, OccupancyStamp, PendingKind, LastError, NeedsReview, EditsHeldOrder`. Old `hotelpos.draft.<n>` keys are moved on first read and removed.
- Desktop: `%LocalAppData%\HotelPOS\<profile>\drafts\<StorageId>.json`; `LocalDraft` gains the same fields plus `PendingRequest, PendingIsAppend`. Old `table-<n>.json` files are moved on first read and deleted. `ILocalDraftStore` is now keyed: `Load(DraftKey)`, `List(userId)`, `HasDraftForTable`, `Save`, `Delete(DraftKey)`, `TrySave`, `TryDelete(DraftKey, …)`.
- Android query parameters on the builder: `draft` (Guid) and `bill` (letter). Desktop `OrderBuilderContext` gains `DraftId`.

**Behaviour**
- Android: `DraftStore.ListAsync/LoadAsync/SaveAsync/RemoveAsync/TrySaveAsync/TryRemoveAsync` by key; `DraftRecovery` (Retry, Check status); `DraftList` component on My orders; held orders edited with Replace + Submit; Resume of a held order opens the builder.
- Desktop: `DraftListViewModel` + `LocalDraftRecovery` on the Orders screen; `IOrdersApi.GetByKeyAsync`; stored request replayed verbatim.
- Terms used on both clients: "Unsent draft", "Waiting for confirmation", "Failed", "Held order", "Add more items", "Recovered draft — check before sending".

## Existing tests changed (all for intentional behaviour change)

- `DraftAndDeviceTests`: `Draft_RoundTrips_PerTable_AndKeepsThePendingKey`, `GuardedSaveAndRemove_…`, `CorruptDraft_IsDropped_NotThrown` now use `DraftKey` instead of a table number (same assertions).
- `WaiterScreensTests`: reads of the stored draft go through the keyed slot (4 tests: `Builder_DraftKeepsOrderNotes_…`, `Builder_AConflictOnSend_…`, `ChairConflict_KeepsTheCart_…`, `Builder_OnASlotHoldingAnotherUnconfirmedSend_NeverOverwritesIt` — the last now compares key, request and lines instead of the raw JSON because migration rewrites the seeded legacy record); two `NotContain(StartsWith("hotelpos.draft."))` assertions widened to `"hotelpos.draft"` so they still cover the new prefix; `MyOrders_HeldTab_ShowsDrafts_AndResumeOpensTableOrder` expects `tables/8/order/8/add` (was `tables/8`).
- Desktop `OrderBuilderTests` (`Exists(5)` -> `HasDraftForTable`, `Load(5)` -> keyed ×4, the guarded-slot test uses a takeaway key) and `OrderBuilderPortionTests` (two seeded drafts got a `Key`).
- No assertion was deleted or weakened.

## Test counts

| Project | Before (Phase 5 gate) | Now | New tests |
|---|---|---|---|
| Client | 327 | 367 | 40 (`DraftIdentityTests` 12, `WaiterDraftIdentityScreensTests` 7, `WaiterStaleDraftScreensTests` 6, `WaiterPendingDraftScreensTests` 9, `WaiterHeldOrderScreensTests` 6) |
| Desktop | 570 (+2 skipped) | 606 (+2 skipped) = 608 | `LocalDraftIdentityTests` 9, partial `OrderBuilderViewModelTests` +21 (identity 6, stale 5, pending 7, held 3), `DraftListViewModelTests` 6 |
| Application | 500 | not run in full (Application Floor namespace: 143 green, includes the 2 new `OccupancyStampTests`) | 2 |
| Domain / Api | 680 / 275 | not run (no change in those projects) | 0 |

`dotnet build HotelPOS.sln`: 0 errors.

One full Desktop run hung (the WPF `ScreenRenderingTests` cases each ran into their 3-minute limit and the test host never finished; the same cases pass alone in 2 m 51 s and the
rest of the suite passes in 2 s). It was run next to another agent's builds and tests; it was not reproduced. The second full run, into its own output folder, passed
in 4 m 1 s: 606 passed, 2 skipped, 0 failed. A hung test host from the first run is still idle on this PC (it was not killed on purpose).

## RED honesty

- Seen failing at runtime: Android Task 3 (9 tests against the Task 2 source), Android Task 5 (6 tests against the Task 3 source, after the implementation had been reverted for the check).
- Seen failing only as compile errors (type or member missing): Android and desktop store tests and Application `OccupancyStampTests` (Tasks 1, 2), Android stale-draft tests, all desktop Task 3 view-model tests.
- **Written after the code:** the Android builder page tests of Task 1 (`WaiterDraftIdentityScreensTests`); their sensitivity was checked by mutation (making every takeaway share one id turns `TwoTakeawayBuilders_…` red), the rest were not mutation-checked.
- Desktop held-order tests (`HeldOrderTests`) pin behaviour that already existed; they were never red.

## Gaps and unverified

- No device or visual check of anything: the Android draft list, banners and stale panel, and the WPF draft strip on Orders / the recovered-draft banner were not looked at. The Desktop `ScreenRenderingTests` (bindings render without errors) pass.
- ORD-010 "Review & resend" and the `AppendConflictDto` contract are Track A / merge-step work. ORD-009 `[Idempotent]` on submit is Track A; the clients do not send a key on submit yet.
- Android table page still shows "New order" / "Resume order" per table, not per draft; with several drafts on one table the list on My orders is the way to a specific one.
- The desktop table map tile still shows a single "draft" mark per table (`HasDraftForTable`).
- Held-order edit on Android was tested with fakes only (no real server): the Replace / Submit routes and bodies are those the desktop already uses.
- `RowVersion` of a held order is read once; a conflict refreshes it and keeps the cart, so the waiter's resend overwrites the other device's edit knowingly.
- Phase 21 / UAT: migration of real old drafts (a phone with unsent carts, a terminal with `table-<n>.json` files) has only run on test data.
