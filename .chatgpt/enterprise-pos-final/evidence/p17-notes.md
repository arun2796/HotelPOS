# Phase 17 notes - Realtime sync + crash recovery (code-only, untested)

Branch `feature/p17` (worktree `HotelPOS-p17`), from `870d982` (Phases 1-11). Build only: no tests written or run, no EF migration created.
Whole solution (`HotelPOS.sln`, test projects included) built with 0 errors at the end.

## Commits (oldest first)
- 526486f server: `RealtimeSequencer`, sequenced notifier + `SyncMark` broadcast, `GetSyncState`, station join at connect (RT-006, RT-008 server part)
- e9dcc68 Desktop: `RefreshCoordinator` (Contracts), table map trailing refresh + safety reload, gap resync, station header/query, `IRefreshable` on builder/day-end/reports/GST (RT-003/006/007/008)
- d7aeb1d Android/Client.Shared: coordinators on every live page, web gap resync, all `Reconnected` handlers awaited, station in hub URL (RT-004/006/007/008/009)
- 0e17834 recovery: orphaned idempotency keys released at start, `ISafetyPolled` boards polled by the shell, restored pending send checks its key (RC1-RC3)
- (next) this note

## Coded (untested)
- RT-003 Desktop table map: event bursts go through `RefreshCoordinator` (250 ms coalescing, single-flight, one trailing run); `RefreshAsync` no longer drops a call made while busy (sets a dirty flag, runs once more); safety reload every 60 s while connected, every 15 s while the hub is down; the open order is reloaded with the map.
- RT-004 Android: TableDetails, OrderBuilder, Completed (the three that did one load per event) and Tables/Home/MyOrders/Kitchen/Stock (hand-made debounce) use `RefreshCoordinator`; no overlapping loads, so no last-response-wins and no repeated "Chair N is no longer free" toasts. Tables and My orders also get the 60 s / 15 s safety reload.
- RT-006 Sequence + gap detection: see Contracts below. Both clients feed every `SyncMark` to a `SequenceGapDetector`; a hole, a changed epoch or a server-flagged lost event raises the same resync as a reconnect (Desktop: `Reconnected` with `RealtimeResyncEventArgs`, Android: the `Reconnected` multicast).
- RT-007 Desktop: `IRefreshable` on `OrderBuilderViewModel` (menu/stock, free chairs, locks reloaded; cart, notes, seat and chair choices kept), `DayEndViewModel`, `ReportsViewModel`, `GstHubViewModel`; the open table's order is refreshed by the map. Android builder: reconnect re-reads menu/stock and table context through the coordinator. `ReconnectCoordinator` no longer lets a failing page throw unobserved.
- RT-008 (open since Phase 8): `?stationId=N` (and header `X-Station-Id`) on the hub connection; `OnConnectedAsync` joins the station group and skips `role:kitchen` for a kitchen user, so there is no all-stations window after a reconnect. Clients still call `JoinStation` after connect (awaited, one retry, failure logged) as a fallback for an older server; Desktop keeps the header current when the station changes.
- RT-009 `WebRealtimeClient`: every `Reconnected` handler is run and awaited (`Task.WhenAll`), each in its own try/catch.
- RC1/RC2 SignalR down + HTTP up: Desktop shell reloads the page on screen every 15 s while the hub is not connected (60 s while connected) for read-only boards marked `ISafetyPolled` (billing queue, active orders, completed orders, dashboard, cashier home); table map and Android Tables/My orders do the same themselves. KDS keeps its Phase 8 reloads.
- RC2 server restart mid-append: at start `IdempotencyCleanupService` calls `IIdempotencyStore.ReleaseOrphansAsync` and deletes keys still "in progress" that were created before this process started, so the retry runs at once instead of waiting out the 2-minute stale window. Create/append/supplemental/payment commands already look their durable key up first (`Order.IdempotencyKey`, `OrderBatchKeys`, `Payments.IdempotencyKey`), so a request that had committed is answered, not repeated.
- RC2 Android process kill with a pending draft: a draft restored with an unconfirmed key asks `GET orders/by-request/{key}` once on open; found -> the order is shown and cart/draft cleared, otherwise nothing changes (the manual "Check status" and the verbatim replay Send from Phase 6 remain).

## Schema needs
None. No entity, column or index changed.

## API / contract / event changes (for doc 28)
- New hub event `SyncMark` (`HubEvents.SyncMark`), payload `SyncMarkEvent { Epoch, Sequence, EventName, Resync, OccurredAtUtc }`, sent to ALL connections after every event, in order (the notifier serialises number + send + mark, 5 s send timeout).
- `RealtimeEvent` base record gets optional `Sequence` (long?) and `Epoch` (string?), stamped by the notifier on every payload derived from it; old clients ignore them (System.Text.Json). Non-`RealtimeEvent` payloads are not stamped (the mark still covers them).
- New hub method `GetSyncState()` -> `SyncState { Epoch, Sequence }` (`HubMethods.GetSyncState`).
- Hub connection accepts station in query `stationId` or header `X-Station-Id` (`HubRoutes.StationQuery`, `HubRoutes.StationHeader`); header wins. `JoinStation/LeaveStation` unchanged.
- `IIdempotencyStore.ReleaseOrphansAsync(DateTime, CancellationToken)` added as a default interface method (existing implementers and fakes compile unchanged).
- New classes: `Contracts/Realtime/RealtimeSequence.cs` (`SyncMarkEvent`, `SyncState`, `SequenceGapDetector`, `SequenceVerdict`), `Contracts/Realtime/RefreshCoordinator.cs`, `Api/Hubs/RealtimeSequencer.cs` (singleton), Desktop `RealtimeResyncEventArgs`, `ISafetyPolled`.
- `SignalRRealtimeNotifier` ctor gains an optional `RealtimeSequencer`; `RestaurantHub` ctor gains an optional `RealtimeSequencer`.

## Rulings
- Ruling: gap detection runs on a separate `SyncMark` broadcast to everyone, not on a number inside each event - event payloads reach only their audience, so a per-event sequence would show a "gap" for every event a client was never meant to get; marks are contiguous for all clients, so a hole really means loss. Event payloads are also stamped (`Sequence`, `Epoch`) for diagnostics and future per-entity ordering. Cost if wrong: one tiny extra message per event per client; if marks are dropped by a proxy the clients over-refresh (safe).
- Ruling: "per restaurant" = per API process (one restaurant per server); the counter is in memory and restarts at 1, the epoch (new Guid per start) tells clients "server restarted" -> full refresh. Cost if wrong: a second API instance behind a balancer would need a shared counter.
- Ruling: a lost server send (exception/5 s timeout) is flagged `Resync` on its mark so every client reloads, instead of only logging as before. Cost if wrong: occasional extra reload after a slow connection.
- Ruling: the coordinator starts on the caller's context and resumes there (no `ConfigureAwait(false)`), so reloads may touch UI collections as the old direct calls did; the first reload runs 250 ms after the request (leading delay) - same latency as the old debounce.
- Ruling: Desktop resync reuses `IRealtimeClient.Reconnected` with a `RealtimeResyncEventArgs` subclass instead of a new interface member, so test fakes of `IRealtimeClient` still compile; the shell shows no "Reconnected" bell entry for a gap.
- Ruling: shell safety polling is opt-in (`ISafetyPolled`) and only for read-only boards - a timed reload of an editing page (settings, users, floor editor) would overwrite what the user is typing. Cost if wrong: editors do not self-heal while the hub is down (they reload on reconnect as before).
- Ruling: on app restore the builder auto-looks-up its pending key only to FINISH a found order; it never auto-clears a not-found key (the first request may still be committing). Cost if wrong: waiter taps "Check status" once.
- Ruling: orphaned idempotency keys are released by deleting them at start (rows older than the process start). Cost if wrong: on an endpoint that has no durable-key lookup a request that committed just before the crash would run again on retry - the same exposure the stale-after-2-min rule already had, only sooner.
- Ruling: Desktop KDS, Android KDS and Stock keep their own reload timers; `RefreshCoordinator` replaces only their hand-made debounce (Android).

## Existing tests expected to break or change behaviour
- Desktop `TableMapViewModelTests` that raise a hub event and immediately assert a map reload / call count: the reload is now coalesced and starts 250 ms later; tests need to await the coordinator or the delay.
- Desktop tests constructing `ReconnectCoordinator` now own a 15 s `Timer` (harmless, but a test with a page that is `ISafetyPolled` and a long wait would see extra refreshes).
- Client (bUnit) tests that fire a realtime event on Tables/Home/MyOrders/Kitchen/Stock/TableDetails/OrderBuilder/Completed pages and assert a load within a few ms: same 250 ms coalescing; `FakeRealtime`-style fakes that call `Reconnected` still work (handlers are awaited concurrently now).
- Any test that counted `WebRealtimeClient` reconnect handler order (now concurrent).
- Api tests with a fake hub that assert the exact messages sent: each publish now also sends a `SyncMark` to `Clients.All`.

## Gaps
- No tests written or run; nothing exercised on a real LAN drop, server restart or killed phone. The `Headers` dictionary of the Desktop hub connection may be read-only after build on some runtimes (guarded by try/catch; the awaited `JoinStation` then covers a station change).
- Per-entity ordering (apply an event only if `EntityVersion`/`Sequence` is newer) is not coded: the single-flight coordinator removes the overlapping-load case it was meant for; patches by event are still applied as they arrive.
- Desktop order builder has no auto "what did my key do" on restore (only Android got it); desktop drafts keep Phase 6 behaviour.
- Android Home page and desktop Kitchen/Stock pages have no 15 s down-polling beyond what they already had; Android TableDetails/OrderBuilder have no safety timer (events + reconnect + gap only).
- RC2 items not changed because Phase 2B/6 already cover them: lost HTTP response after commit, duplicate retry, payment key reuse (`BillDetailViewModel` keeps key + request on unknown outcome).
- A multi-instance API would need a shared sequence (not in scope).

## Likely merge conflicts
- `Contracts/Realtime/HubEvents.cs` (adds constants + `RealtimeEvent.Sequence/Epoch`; Phases 12/16/18 may add events nearby - additive).
- `Api/Hubs/RestaurantHub.cs` and `SignalRRealtimeNotifier.cs` (Phase 12 hub authorization, Phase 16 publishing performance): the notifier body was rewritten (one lock, stamp, event, mark); keep the stamp + mark when merging a performance change.
- `Api/Common/ApiServiceRegistration.cs` (one added `AddSingleton<RealtimeSequencer>()` line).
- `Application/Common/Interfaces/IIdempotencyStore.cs`, `Infrastructure/Services/IdempotencyStore.cs` (Phase 12 may touch the store).
- `Desktop/Modules/Tables/TableMapViewModel.cs`, `Orders/OrderBuilderViewModel.cs`, `Reports/ReportsViewModel.cs` (Phase 18), `Shell/ReconnectCoordinator.cs`, `Services/Navigation/Navigation.cs`, `Services/Realtime/RealtimeClient.cs`.
- `Client.Shared/Pages/Waiter/{TablesPage,HomePage,MyOrdersPage,TableDetailsPage,OrderBuilderPage}.razor`, `Kitchen/{KitchenPage,StockPage,CompletedPage}.razor` (small blocks: `ScheduleRefresh` bodies, `RequestLoad`/`RequestLive`, dispose lines), `Services/WebRealtimeClient.cs`.
