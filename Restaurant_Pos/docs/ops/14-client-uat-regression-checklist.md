# Client UAT regression checklist (run before every release)

Every defect the client has reported on real devices is listed here with the automated tests that guard it and the manual
check to repeat in the real apps. A release is not handed over until:

1. The five test projects pass one by one (the solution build trips over the Android workload, see `09-android-app.md`):
   `HotelPOS.Domain.Tests`, `HotelPOS.Application.Tests`, `HotelPOS.Api.Tests`, `HotelPOS.Client.Tests`, `HotelPOS.Desktop.Tests`
   (an absolute `-p:OutDir=` avoids bin folders locked by a running app; `HOTELPOS_TEST_POSTGRES` must be set).
2. The manual rows below are walked on an isolated PostgreSQL database with the release binaries (Windows app + the APK that ships),
   and each result is written into the UAT report (`.chatgpt/product-completion/FINAL_ACCEPTANCE.md`).
3. No expected result in a guarding test was changed to make a build pass. When the client asks for a behaviour to change, the test
   is rewritten to the new behaviour in the same commit and the change is named in the commit message and the UAT report.

Add a row for every new client defect in the commit that fixes it.

## Seating, bills and tables

| # | Reported | Guarded by (automated) | Manual check |
|---|---|---|---|
| R1 | Independent orders on a partly occupied table | `Desktop.Tests/Tables/PartialTableAndPaidSeatedTests.cs`, `Api.Tests/TableChairOrderAcceptanceTests.cs` | T01 Bill A on C1-C2, New customer on C3-C4 = Bill B, two orders, two KOTs |
| R2 | Add guests to an existing Bill A never creates Bill B (2026-12-09) | `Application.Tests/Floor/AddGuestsToBillTests.cs`, `Desktop.Tests/Tables/AddGuestsTests.cs`, `Client.Tests/WaiterScreensTests.AddGuests.cs` | Windows + Android: Bill A C1-C2, Add guests C3-C4, same order number, 4 guests |
| R3 | Explicit separate Bill B | `Desktop.Tests/Tables/AddGuestsTests.cs` | "New customer · Bill B" creates a second order on the free chairs only |
| R4 | Merged-table guest allocation (2026-12-09) | `Application.Tests/Floor/AddGuestsToBillTests.cs`, `Application.Tests/Floor/MergedTableScenarioTests.cs` | Join T01+T02, add guests on T02, chairs named T02-C1.. |
| R5 | One shared order over several physical tables; both tables show the order's progress (2026-12-10) | `Application.Tests/Floor/ServingChairsTests.cs` (joined tables test) | Both tiles show Preparing/Ready and the same order number on Windows and Android; chairs keep their own occupancy; total counted once |
| R6 | Add guests panel easy to see (2026-12-10) | `Desktop.Tests/Rendering/ScreenRenderingTests.AddGuests.cs` (light + dark, Confirm visible, no horizontal scroll), `Desktop.Tests/Tables/AddGuestsTests.cs` | 1366x768 laptop, light and dark theme: per-table sections, counts, Confirm N guests visible |
| R7 | PaidSeated chair management and selective departure | `Api.Tests/TableChairOrderAcceptanceTests.cs`, `Api.Tests/FloorSeatingApiTests.cs` | Pay Bill A, guests still seated; release chosen chairs only |

## Ordering and kitchen

| # | Reported | Guarded by (automated) | Manual check |
|---|---|---|---|
| K1 | Additional items under the same bill; independent additional KOT batches | `Application.Tests/Orders/AppendRulesTests.cs`, `Api.Tests/OrderAppendRulesApiTests.cs`, `Client.Tests/WaiterAppendRulesScreensTests.cs` | Continue order, add a dish: same order, KOT n-2 with only the new dish |
| K2 | Dish for one chair, several chairs, or the whole party; KOT names the serving chairs, not the party's other chairs (2026-12-10) | `Application.Tests/Floor/ServingChairsTests.cs`, `Client.Tests/ServingChairsComposerTests.cs`, `Client.Tests/WaiterScreensTests.CustomerContext.cs` | Android: Bill A C1+C2, dish for C1 -> KOT "Serve T01-C1"; later dish for C2 -> new KOT "T01-C2"; 2 Dosa for C1+C3 = one line of 2 (bill, stock); Whole party -> "Whole party"; joined T01+T02 dishes name T01-C1 / T02-C1. Check KDS (Windows + Android), KOT PDF, thermal print and a reprint |
| K3 | Item modifier and portion editing | `Api.Tests/MenuPortionApiTests.cs`, `Client.Tests/WaiterScreensTests*.cs` (UAT-02 edit-in-place) | Edit a cart line's portion and extras; the price follows |
| K4 | Default Send to Kitchen; optional explicit quick billing | `Desktop.Tests/Orders/QuickBillTests.cs` | Takeaway: Send never bills; "Bill & send" / Quick bill does |
| K5 | Separate kitchen and payment statuses; paid TA/DL stay active until handed over (2026-12-09) | `Application.Tests/Orders/OperationalVisibilityTests.cs`, `Desktop.Tests/Orders/TakeawayStatusTests.cs` | Pay a takeaway before Ready: it stays in Active until handover |
| K6 | Desktop takeaway / delivery continuation; delivery customer details restored | `Desktop.Tests/Orders/ContinueDeliveryBuilderTests.cs`, `Client.Tests/DeliveryContinuationScreensTests.cs` | Continue a delivery: name, phone, address still filled |
| K7 | Parcel charge once per line | `Domain.Tests/Billing/ParcelChargePerLineTests.cs`, `Client.Tests/ServingChairsComposerTests.cs` | Idli x4 parcel = 4 x price + one packing charge |
| K8 | Live stock integrity | `Api.Tests/LiveFindingsApiTests.cs`, `Api.Tests/ReconciliationApiTests.cs` | Quota item: ordering 2 for two chairs takes 2 from stock |
| K9 | Home → Quick Action → New order took the chairs only at Send; the Tables entry locked them first (2026-12-11). Both entries now lock on the server before any dish | `Client.Tests/WaiterScreensTests.QuickActionLock.cs`, `Application.Tests/Floor/QuickActionChairLockTests.cs` | Android: Quick Action → table → C1, C2: a dish is refused until Lock chairs; the server shows C1, C2 taken at once and a second device cannot take them; dish for C1 → first KOT "Serve T01-C1"; Quick Action on the same table offers Bill A (continue) or a new bill on the free chairs; an empty held order cancelled frees its chairs; the Tables entry still works |
| K10 | Desktop: with many guests or joined tables the chair and seat chips left the menu almost no room (2026-12-11) | `Desktop.Tests/Rendering/ScreenRenderingTests.MenuWorkspace.cs` (2-16 guests, single and joined, 1024x768 / 1366x768 / 1920x1080 / 125% / 150%, light + dark, resize keeps the cart) | 8-guest held order on T01+T02: one summary line ("Tables T01 + T02 | Bill A | 8 guests | Chairs …", "Serve to: …"); Change chairs opens a capped panel; dishes stay visible at 1024x768; resize and theme switch keep cart, quantities and seats |
| K11 | Android: Merge table was missing for a dine-in order opened from Quick Action or My orders (`orders/{id}`) but present from Tables (2026-12-16). The page gated table actions on the route and sent the route Id (0 there) to the merge API | `Client.Tests/WaiterScreensTests.TableOpsParity.cs` (same actions and summary from Tables, My orders and the builder link; merge POSTs the order's own table from every entry; bill requested / paid / takeaway / no tables.operate hide it; merge conflict reloads), `Application.Tests/Floor/AddGuestsToBillTests.cs` (held draft, merge before food, ten guests) | Quick Action → T03 → lock C1-C4 → builder shows Merge table / Add guests → merge T11 → Add guests to Bill A (6) → one order of 10; My orders and Tables show the same actions; KOTs for T03-C1 + T11-C1 and T11-C4; one bill "Tables T03 + T11"; pay; Mark departed frees both tables; other tables' groups unchanged |
| K12 | A joined party's My orders / Home card read "Chairs 1,2,3,4,5,6" for T03-C1..C4 + T11-C1..C6 (2026-12-16) | `Application.Tests/Floor/AddGuestsToBillTests.cs` (`HeldDraft_MergeBeforeFood_…`) | My orders card: "Tables T03 + T11 - Bill A - Chairs T03: 1-4; T11: 1-6" |

## Billing and cash

| # | Reported | Guarded by (automated) | Manual check |
|---|---|---|---|
| B1 | Final invoice of merged tables lists every table and its chairs (2026-12-10) | `Application.Tests/Floor/ServingChairsTests.cs` (pre-payment + final invoice), `Client.Tests/SeatingLabelJoinedTablesTests.cs` | Pre-payment bill and final invoice (Windows thermal + PDF, Android PDF): "Tables T01 + T02", T01 chairs, T02 chairs, guests; reprint after departure unchanged |
| B2 | Cross-waiter bill combination | `Application.Tests/Billing/CrossWaiterCombineTests.cs`, `Desktop.Tests/Tables/CombineOrdersTests.cs` | Cashier combines two waiters' bills |
| B3 | Duplicate order / payment prevention | `Api.Tests/PrePaymentBillingAndIdempotencyApiTests.cs`, `Client.Tests/IdempotentSenderTests.cs` | Double-tap Pay and Place order: one payment, one order |
| B4 | Cash-shift reconciliation | `Api.Tests/ShiftReconciliationApiTests.cs`, `Application.Tests/Cash/ShiftTests.cs` | Open shift, take cash, close: expected = counted |
| B5 | Role permissions | `Api.Tests/AuthorizationMatrixTests.cs`, `Application.Tests/Security/RoleCorePermissionTests.cs` | Waiter cannot open another waiter's invoice |

## Build gate

- NuGet audit is on and fails on high-severity advisories. On 2026-12-10 two new advisories (GHSA-jhxf-6qff-p2jg,
  GHSA-rqwp-67g9-2w53) broke restore; the transitive packages were lifted in `Directory.Packages.props`. A failing restore is fixed
  by lifting the package, never by turning the audit off.
- 2026-12-11: GHSA-fq9x-gv3c-8fxr flagged Microsoft.Extensions.Identity.Core 10.0.13. Its patched 10.0.16 needs the same servicing line
  underneath, so every Microsoft 10.0.13 pin moved to 10.0.16 together (lifting one alone fails restore with NU1605).
