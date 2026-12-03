# Phase 7 notes - Waiter workflow (code-only, untested)

Branch `feature/p7` (from cb449da). Build only; no tests written or run.

## Commits
- 47cb681 feat(waiter): `GET api/waiter/home`, `GET api/waiter/frequent-items` (server)
- 391c9c0 feat(waiter-ui): Android/Client.Shared waiter home, continue order, per-ticket pickup, Frequent chip, short-code ranking
- (next commit) desktop waiter home panel, API method, short-code ranking, authorization-matrix lines, this note

## Coded (untested)
- WT1 / WT2: Waiter home sections (My groups, Pending KOTs, Ready to pick up, Bill requested, Held orders, Local drafts via `DraftList`, Available tables, connection banner) on Android (`Pages/Waiter/HomePage.razor`) and desktop dashboard waiter view (`DashboardViewModel` + `DashboardView.xaml`: My groups, Ready tickets, summary line; held list is loaded but not shown in XAML yet). Server: one projection query `GetWaiterHomeQuery`, ownership filter `Order.WaiterId == me`.
- WT1: "Continue order" goes straight to the builder (`tables/{t}/order/{id}/add` or `orders/{id}/add`; desktop `OrderBuilderContext` AppendItems): table/bill/chairs are fixed by the order, nothing re-asked.
- WT3: short-code search ranking (exact `MenuItem.Code`, then prefix, then menu order) on both clients; "Frequent" chip fed by server top-12 of last 7 days; favourites, sticky `CartBar`, review sheet already existed.
- WT4: Ready tickets listed one row per ticket with Confirm pickup acting on that ticket id (`POST api/kitchen/orders/{id}/pickup`, existing); home refreshes on `KitchenTicketUpdated`/`BillRequested`/order events (no manual refresh).
- WT5: verified existing behaviour, unchanged: bill request is per order (`POST orders/{id}/request-bill`), "Payment pending" label, no pay/refund controls for waiter. Home shows bill requests per group.

## Schema changes needing a migration
None. `MenuItem.Code` already exists and serves as the short code (no `ShortCode` column added).

## API / contract changes (for doc 28)
- New `GET api/waiter/home` -> `WaiterHomeDto` (Groups, PendingTickets, ReadyTickets, BillRequests, HeldOrders, AvailableTables, MyTableCount, AvailableTableCount, ServerTimeUtc). Roles Admin, Manager, Waiter (a non-waiter sees only its own orders). Max 100 groups/held, 200 tickets.
- New `GET api/waiter/frequent-items` -> `FrequentItemDto[]` (MenuItemId, Quantity), last 7 days, non-draft/non-cancelled orders, active+available items, top 12, floor-wide.
- New DTOs in `Contracts/Orders/WaiterHomeContracts.cs`: `WaiterHomeDto`, `WaiterTicketDto`, `WaiterAvailableTableDto`, `FrequentItemDto`.
- `IFloorApi.GetWaiterHomeAsync` (desktop), `WaiterApi.GetHomeAsync/GetFrequentItemsAsync` (client).
- `authorization-matrix.txt`: two lines appended (AMW--).

## Rulings
- Ruling: short code = existing `MenuItem.Code`, no new column - the field is already unique-normalized, shown and searched; a second code adds editing work in the menu area (Phase 11) - cost if wrong: add `ShortCode` later (one nullable column).
- Ruling: new controller `WaiterController` instead of editing Orders/Menu/Floor controllers - avoids merge conflicts with Phases 8-11 - cost: one more controller.
- Ruling: favourites stay local per device/user (Phase 20.7 store); "frequent" is the server list - matches the brief; cost: favourites do not follow the waiter to another phone.
- Ruling: "Bill requested" list = my groups with status BillRequested or Billed; Payment pending is derived from that, not from Bill rows (part-paid detail stays on the table page) - cost: part-paid bills show as Billed until paid.
- Ruling: desktop Continue is offered for dine-in groups in Submitted..Served only; later states open the table page (withdraw bill / supplemental rules from Phase 6).

## Existing tests likely to break
- Client: `HomePage` bUnit tests that count sections/headings (new sections and one extra GET `api/waiter/home`; the fake HTTP handler must answer or return failure - page falls back to old sections on failure). `FavouritesStore.Search` ordering test only if it has an exact-code/prefix case that expects menu order.
- Desktop: `DashboardViewModelTests` / `DashboardPanelTests` use NSubstitute for `IFloorApi`; unmocked `GetWaiterHomeAsync` returns a default result (handled: nulls/exceptions ignored). `ScreenRenderingTests` render the dashboard XAML (new bindings: MyGroups, ReadyTickets, WaiterHomeSummary, ContinueGroupCommand, ConfirmTicketPickupCommand).
- Api: `AuthorizationMatrixTests` (matrix updated by hand, verify).

## Possible merge conflicts
- `HotelPOS.Client.Shared/Pages/Waiter/OrderBuilderPage.razor` and `Services/FavouritesStore.cs` (any phase touching menu search/categories).
- `DashboardViewModel.cs` / `DashboardView.xaml` (Phase 9/10 cashier dashboard edits), `Desktop/Services/Api/Apis.cs` (IFloorApi), `OrderBuilderViewModel.cs` (search ordering, one line).
- `tests/HotelPOS.Api.Tests/authorization-matrix.txt` (every phase appends; keep sorted by path).
- No edits in Kitchen, Billing, Payment, Shift, Menu or Stock code.

## Gaps
- No bUnit/Application tests (planned: home sections, continue-order, `GetWaiterHome` ownership filter, frequent query) - Phase 19.
- Desktop: held orders and available tables not rendered (data loaded only for groups/ready/held collections); no local-draft section; no Frequent chip or favourites change.
- Pending KOT list is read-only; Phase 8 amendment/recall events not surfaced.
- "Pickup history" is the existing table-page ticket list; no separate Picked history on home.
- No device/screenshot check (393x852) of any new section.
