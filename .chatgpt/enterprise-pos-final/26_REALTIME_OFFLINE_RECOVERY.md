# 26 Real-time sync, offline and crash recovery — source audit (+ security revalidation)

Read-only review @ `6e770eb`. No LAN-drop, server-restart or app-kill test was executed; every finding below is from code paths. Prior doc `.chatgpt/audit/13_*` said reconnect/offline behaviour was "not verified" — still true at runtime.

## 1. Event model
- Hub `/hubs/restaurant` (`Api/Hubs/RestaurantHub.cs`), `[Authorize]`, keep-alive 15 s / client timeout 30 s (`ApiServiceRegistration.cs:60-65`). Publishing via `IAfterCommit` (after DB commit) → `SignalRRealtimeNotifier.PublishAsync` (`SignalRRealtimeNotifier.cs:17-44`); **send failures are logged and dropped** (`:39-43`).
- Events (`Contracts/Realtime/HubEvents.cs:10-39`): TableStatusChanged, ChairStatusChanged, TableJoined, FloorLayoutChanged, ReservationChanged, MenuChanged, OrderCreated/Updated/Cancelled, OrderAccepted/Preparing/Ready/Served, KitchenTicketCreated/Updated, BillRequested, BillUpdated (+ ChangeType Claimed/Released/Discount/Finalized/Payment/Reopened/Voided/Refunded/Split), PaymentCompleted, PaymentFailed, ShiftChanged, BusinessDayClosed/Reopened, DayEndDue, PeriodStatusChanged, ExpenseChanged, DeviceStatusChanged, ServerNotice, TemplateActivated, DocumentPrinted, PrintFailed.
- Payload versioning: order/bill events carry `EntityId`, `EntityVersion` (row version), `OccurredAtUtc` (`Application/Features/Orders/OrderEvents.cs:27-61`). **No per-stream or global sequence number**; only desktop table tiles drop stale events by timestamp (`Desktop/Modules/Tables/TableTileViewModel.cs:210-235`).
- Audiences: role groups + owner user + station + device (05 doc §3).

## 2. Client handling
| Client | Connection | Resync trigger | Page refresh pattern |
|---|---|---|---|
| Desktop `Services/Realtime/RealtimeClient.cs` | auto-reconnect forever (`:340-349`) + own start loop (`:228-261`); status Disconnected/Connecting/Connected/Reconnecting surfaced in shell | `Reconnected` only after an outage (`:290-305`) → `ReconnectCoordinator` refreshes the **current page if `IRefreshable`** + shell data + one bell entry (`Shell/ReconnectCoordinator.cs:43-63`); MenuCache, ShiftBar subscribe themselves | TableMap: full `GET /map` on every order/bill/kitchen event (`TableMapViewModel.cs:211-222, 483-498`) with drop-if-busy guard (`:243-248`); KDS: event-driven + full reload every 60 s (`KitchenDisplayViewModel.cs:951-966`); BillingQueue 30 s timer (`BillingQueueViewModel.cs:213`) |
| Android `Client.Shared/Services/WebRealtimeClient.cs` | auto-reconnect forever (`:331-335`), `Closed` → retry 5 s (`:79-89`), Ping round-trip before declaring Connected (`:279-289`) | `Reconnected` after auto-reconnect (`:69-78`) or after a failed/closed start (`_needsResync`, `:247-261`) | Tables/Home/MyOrders/Kitchen/Stock: 250 ms trailing debounce (e.g. `TablesPage.razor:399-404`, `KitchenPage.razor:272-277`); TableDetails, OrderBuilder, Completed: **one full load per event, no debounce/single-flight** |
| Writes | Desktop `OrderSubmitter`, payments keep key + request on unknown outcome (`BillDetailViewModel.cs:1000-1041`); Android `IdempotentSender` retries 1/2/4/8 s with one key (`IdempotentSender.cs:31-46`) | Server `IdempotencyMiddleware` stores non-5xx responses keyed by (key, user, route, body hash) (`Api/Common/IdempotencyMiddleware.cs:43-91`) | |
| Drafts | Desktop `LocalDraftStore`; Android `DraftStore` in MAUI `Preferences` (`MauiHostServices.cs:38-65`), saved on every cart change (`OrderBuilderPage.razor:726-734`) with `PendingKey` | | |

Scenario coverage (from code): wifi drop → status changes, drafts kept, sends retried ~15 s then "Not confirmed by the server" (`OrderBuilderPage.razor:869-871`) ✔; SignalR down/HTTP up → desktop KDS self-heals in 60 s, others stale until reconnect (RT-005); app killed → Android draft + pending key survive ✔ but replay can fork (RT-001); server/DB restart → idempotency rows in DB ✔, approval tokens (memory) lost — re-approve ✔; lost response → key replay ✔ unless the body changed (RT-001/002); duplicate retry ✔ server dedup; delayed/out-of-order → only table tiles guarded (RT-004/006); lock/claim expiry → bill claim refresh timer (`BillDetailViewModel.cs:1289`) + cleanup service ✔, order lock 5 min TTL, enforcement partial (05 doc SEC-004).

## 3. Issues

### RT-001 — Android: a send whose response was lost can be duplicated after reopening the builder · P1
- Evidence: `WebDraft` stores lines, guests, notes and `PendingKey` but **not** bill letter, selected chairs, order type or delivery fields (`Client.Shared/Services/DraftStore.cs:46-64`). On reopen, chairs are re-selected only if still `Free` (`OrderBuilderPage.razor:564-573`), a table without chairs that now has a current order switches the page to append mode (`:590-596`), and the bill letter falls back to the first *still available* letter (`:835`). The server hashes route + body (`IdempotencyMiddleware.cs:43-45, 95-104`) → different body ⇒ `409 IDEMPOTENCY_KEY_REUSED`; Android treats it as a definite refusal, clears the key and shows the raw message (`OrderBuilderPage.razor:873-878`, generic branch after `IsConflict`/`IsTransient` checks at `:861-872`; `ApiResult.cs:25-29` — not transient, not conflict). Desktop at least warns "may already have been sent" (`Desktop/Modules/Orders/OrderBuilderViewModel.cs:973-976`).
- Reproduction: table T5 letter A, chairs 1-2; Send → server commits, Wi-Fi drops before the reply; the 4 retries fail ("Not confirmed…"); waiter backs out (or app is killed) and reopens T5 → draft restored with the old key; letter A now taken → request uses letter B (or append to the new order) → 409 key reused → key cleared → waiter taps Send again → second order (second KOT, second bill) for the same food.
- Root cause: idempotency fingerprint depends on state that is recomputed, not persisted; no "did my key succeed?" lookup.
- Fix: persist the exact request (`CreateOrderRequest`/`AppendOrderItemsRequest` JSON) in `WebDraft.PendingRequest` when the key is minted and replay it verbatim; add `GET /api/orders/by-request/{key}` (server already stores `Order.IdempotencyKey`, prior SEC-4) and call it on restore and on `IDEMPOTENCY_KEY_REUSED` — if found, clear the cart and open that order; never mint a new key automatically after KEY_REUSED.
- Verification: `OrderBuilderPageTests.RestoredPendingDraft_ReplaysIdenticalBody` (bUnit, fake API records bodies), `...KeyReused_LooksUpOrder_DoesNotResend`; API test `CreateOrder_LookupByIdempotencyKey`.

### RT-002 — Android "Save draft" (hold) and "Send" share one pending key · P2
- Evidence: both use `_pendingKey ??= NewKey()` (`OrderBuilderPage.razor:758, 825`); a hold with an unknown outcome keeps the key (`:787-789`); Send uses the same key with `Submit = true` (`:845`) vs hold `Submit = false` (`:775`).
- Reproduction: tap Save draft offline (hold reached server, reply lost) → later tap Send → 409 key reused → key cleared → Send again creates a submitted order while the held draft order also exists (listed under My orders → Held, can be submitted later = duplicate KOT).
- Fix: separate keys per operation kind (store `PendingKind`); on Send with a pending hold key, first resolve the hold via the by-key lookup (RT-001) and submit that order (`POST /orders/{id}/submit`).
- Verification: bUnit `HoldThenSend_UnknownHoldOutcome_SubmitsHeldOrderOnce`.

### RT-003 — Desktop table map: full reload per event, drop-if-busy without trailing refresh · P2
- Evidence: 10 event types call `OnOrderChanged` → `RefreshAsync()` full `GET /map` (+ My Tables/Overview) (`TableMapViewModel.cs:211-222, 483-498`); `RefreshAsync` returns immediately when one is running (`:243-248`) — the event that arrived mid-flight is lost; the 30 s timer only updates elapsed times (`:521-533`).
- Reproduction: kitchen bumps a ticket (Accepted + KitchenTicketUpdated + OrderUpdated within ms) while a cashier pays another table (BillUpdated) → 4+ refresh requests, 3 dropped; if the payment commit lands after the in-flight GET read, the paid table stays "Billing" until some later event.
- Fix: `RefreshGate` (single-flight + dirty flag + 150 ms coalescing): request while running sets `dirty`, loop re-runs once; apply per-tile patches from `OrderUpdatedEvent` where possible; add a 60 s safety reload like the KDS.
- Verification: `TableMapViewModelTests.EventDuringRefresh_TriggersTrailingRefresh`, `...BurstOf10Events_AtMostTwoMapCalls` (fake `IFloorApi` counting calls).

### RT-004 — Android table details / order builder / completed: unthrottled concurrent reloads, last-response-wins · P2
- Evidence: 13 events each start `LoadAsync` (`TableDetailsPage.razor:622-627`), which runs 2–5 sequential GETs and assigns fields without version checks (`:634-691`); builder runs `RefreshTableContextAsync` per event (`OrderBuilderPage.razor:478-484`) and toasts "Chair N is no longer free" on each run (`:580-587`); `CompletedPage.razor:93` per event.
- Reproduction: waiter has T5 open; kitchen marks ready → OrderReady + KitchenTicketUpdated + OrderUpdated + ChairStatusChanged arrive together → 4 overlapping loads (~12 requests); a slower older response can overwrite a newer one (e.g. status flips back to Preparing until the next event); duplicate chair toasts in the builder.
- Fix: reuse the existing `ScheduleRefresh` debounce pattern + a single-flight guard with trailing run (shared `RefreshGate` for Razor); compare `EntityVersion`/`OccurredAtUtc` before applying; de-duplicate chair toasts by chair id.
- Verification: bUnit `TableDetailsPageTests.FourEvents_OneLoad`, `...OlderResponse_Ignored`.

### RT-005 — Android kitchen board has no safety-net reload · P2
- Evidence: `KitchenPage.razor:198` timer only re-renders/announces late tickets; reload only on events (`:179-181`) or reconnect (`:182`). Desktop KDS reloads every 60 s "to repair anything a lost event left behind" (`KitchenDisplayViewModel.cs:961-965`).
- Reproduction: hub stays connected but an event is dropped (publish failure, `SignalRRealtimeNotifier.cs:39-43`; or the station rejoin gap, RT-008) → Android kitchen tablet never shows the new ticket until another kitchen event or a reconnect.
- Fix: 60 s `RefreshAsync` in the existing `_clock` timer when connected; 15 s while `Status != Connected` but HTTP reachable (poll fallback).
- Verification: bUnit with fake clock: no events for 60 s → one `GetTickets` call; disconnected → every 15 s.

### RT-006 — No gap detection: events dropped while connected are never noticed · P2
- Evidence: server swallows publish exceptions (`SignalRRealtimeNotifier.cs:39-43`); payloads have no sequence (`OrderEvents.cs:27-61`); clients resync only on reconnect (`ReconnectCoordinator.cs:43-49`, `WebRealtimeClient.cs:69-78, 247-261`).
- Fix: monotonically increasing `Seq` (Int64, `Interlocked.Increment` in the notifier, reset epoch id on server start) on every event; clients track last seq per connection; a gap or epoch change triggers the same resync as `Reconnected`.
- Verification: `RealtimeSequenceTests.GapTriggersResync` (desktop + web client with fake hub).

### RT-007 — Desktop reconnect refresh skips non-`IRefreshable` pages, including the order builder · P2
- Evidence: `ReconnectCoordinator.cs:46-49` refreshes only `IRefreshable`; `OrderBuilderViewModel`, `DayEndViewModel`, `ReportsViewModel`, `GstHubViewModel`, `TableDetailsViewModel` do not implement it (33 implementers listed by grep, none of these).
- Reproduction: cashier/waiter is in the order builder during a 2-minute outage; another terminal sells out an item or takes the chairs → on reconnect the builder still shows the old stock/chairs; failure surfaces only at Send.
- Fix: implement `IRefreshable` on the builder (reload table context, stock, lock state; keep the cart) and on DayEnd; generic fallback: re-run `OnNavigatedToAsync` for pages without it.
- Verification: `ReconnectCoordinatorTests.OrderBuilder_RefreshedAfterReconnect`.

### RT-008 — Station-bound kitchen screens briefly (or permanently) get all stations after reconnect · P3
- Evidence: every new connection joins `role:kitchen` (`RestaurantHub.cs:77-80`) and leaves it only when the client's `JoinStation` succeeds (`:136-144`); desktop fires JoinStation without awaiting and only logs failures (`RealtimeClient.cs:292-297`); web swallows failures (`WebRealtimeClient.cs:291-304`).
- Fix: pass `stationId` as a hub query parameter and join the station group inside `OnConnectedAsync` instead of the role group; surface a "station not joined" state.
- Verification: hub test `Connect_WithStationQuery_JoinsOnlyStation`.

### RT-009 — Web `Reconnected` multicast awaits only the last handler; one throwing handler stops the rest · P3
- Evidence: `WebRealtimeClient.cs:74-77` (`await handler()` on a multicast `Func<Task>`, no try/catch in this path); pages each add a handler (e.g. `TablesPage.razor:279`, `MainLayout` notification router).
- Fix: iterate `GetInvocationList()`, await each in try/catch.
- Verification: unit test with two handlers, first throws → second still runs.

### RT-010 — Android drafts lose order type and delivery details; one takeaway/delivery draft slot per device · P3
- Evidence: `DraftStore.cs:46-64` (no OrderType/customer/address); `DraftKey => TableId ?? (Delivery ? -2 : -1)` (`OrderBuilderPage.razor:412`).
- Fix: persist OrderType, BillLetter, ChairIds, delivery fields (covered by RT-001's `PendingRequest`) and key non-table drafts by a GUID listed under My orders.
- Verification: bUnit `DeliveryDraft_SurvivesReload_WithAddress`.

## 4. Proposed design (minimal)
1. **RefreshGate** (C# helper shared by desktop VMs and Razor pages): `Request()` → 150 ms coalesce → single-flight → trailing re-run if dirty. Replace drop-if-busy (TableMap) and per-event loads (TableDetails/Builder/Completed).
2. **Versioned events**: `Seq` + `Epoch` on every event; clients resync on gap/epoch change; apply entity patches only when `EntityVersion` is newer.
3. **Safety reloads**: 60 s for every live board (Tables, Kitchen, Billing queue) while connected; 15 s polling while the hub is down but HTTP works; status pill already distinguishes states.
4. **Pending-operation identity**: persist `{Key, Kind, Route, Body}` with the draft; replay verbatim; `GET …/by-request/{key}` for order create/append/hold and payment; KEY_REUSED never auto-mints a new key; UI states "Sending… / Not confirmed — check / Sent #N" (never "sent" before a 2xx or a lookup hit).
5. **Reconnect**: all builder/detail pages `IRefreshable`; station join server-side at connect.

## 5. Security revalidation
| ID | Item | Verified state (source) | Sev |
|---|---|---|---|
| SEC-010 | Committed auth cache | `Restaurant_Pos/.tokcache.json` added in `eb7d866` (2026-11-24), untracked in `4917f86`; still in history on `main`, `origin/main`, `jeeva`, `origin/ak-dev`… — 7 cached sessions (manager1, cashier1×2, waiter1, kitchen1, admin): access JWTs + user/roles + device ids, no refresh tokens, expired (60 min). CI guard blocks re-adding (`.github/workflows/ci.yml:49`). Residual: history purge not done (owner decision); exposes device ids/usernames (relevant with SEC-001). Fix: confirm the signing key on the machine that produced them is not a production key; optional `git filter-repo` + force-push. Verify: `git log --all -- '*tokcache*'` empty after purge. | P3 |
| — | JWT validation | issuer, audience, signing key, lifetime, 1 min skew (`ApiServiceRegistration.cs:140-155`); weak/placeholder key refused at start (`:37-43`); `access_token` query accepted only under `/hubs` (`:160-170`). UNCONFIRMED: whether request logging writes hub query strings (token) to logs. | OK |
| — | Revocation | user/device deactivation enforced per request; permission revocation lags ≤ 60 min → 05 doc SEC-002 | P2 |
| — | Passwords | min length 8 (configurable, clamped) (`Contracts/Auth/AuthContracts.cs:75-101`); lockout shared by login and approvals; login/approval rate limiting (`LoginRateLimitingMiddleware.cs:125-126`); anonymous approval lockout DoS → 05 doc SEC-006 | P3 |
| — | SignalR auth | hub `[Authorize]`; deactivated user/device refused at connect (`RestaurantHub.cs:60-75`); station join permission-checked (`:120-133`); groups by role → 05 doc SEC-002/003 | P2 |
| — | Device auth | name-only, optional → 05 doc SEC-001 | P1 |
| SEC-011 | LAN cleartext | Android `usesCleartextTraffic="true"` + `base-config cleartextTrafficPermitted="true"` and **user CAs trusted** (`AndroidManifest.xml`, `network_security_config.xml:3-7`); WebView `MixedContentMode.AlwaysAllow` (`MainPage.xaml.cs:13`); http allowed for private IPs / single-label / .local/.lan names (`ServerAddress.cs:41-46`, desktop same). Passwords and bearer tokens travel in clear on restaurant Wi-Fi (often shared with guests); `.local`/single-label names spoofable via mDNS/LLMNR. Fix: ship HTTPS by default with the Phase 18 internal CA, pin that CA via `network_security_config` `<domain-config>` instead of trusting all user CAs, keep cleartext behind an explicit "insecure LAN" admin toggle with a persistent warning. Verify: device test — http server address refused unless toggle on; MITM proxy with user CA fails TLS. | P2 |
| SEC-012 | Dependency scanning / Actions | CI advisory gate scans only `HotelPOS.Api` and `HotelPOS.Client.Shared` (`ci.yml:58-63`) — Desktop (MaterialDesign, SignalR client, QuestPDF…) and Android (MAUI) graphs unscanned; actions pinned to tags `@v4` not SHAs (`ci.yml:42-43, 82-83, 98-99`); `permissions: contents: read` ✔, no `pull_request_target` ✔. Fix: scan the solution (`dotnet list HotelPOS.sln package --vulnerable --include-transitive`) on a Windows job; pin actions by SHA + Dependabot. Verify: CI log lists Desktop/Android packages. | P3 |
| SEC-013 | Signing | Desktop updates: signed manifest + SHA-256 + safe file name (`Desktop/Services/Updates/UpdateService.cs:70-119`) ✔. Android release signing passes the keystore password as MSBuild properties on the command line (`build/publish-android.ps1:54-55`) → visible in process listings/binlogs. No Authenticode signing step found for the desktop installer/exe (no `signtool` in `build/`, `installer/`, `scripts/`) — UNCONFIRMED whether signed elsewhere. Fix: `-p:AndroidSigningStorePass=env:HOTELPOS_KS_PASS`; add signtool step with timestamp. Verify: `Get-AuthenticodeSignature` on the installer = Valid. | P3 |
