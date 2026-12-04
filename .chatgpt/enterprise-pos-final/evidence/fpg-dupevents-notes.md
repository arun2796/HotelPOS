# fpg/dupevents - duplicate realtime event delivery

## Root cause (CONFIRMED)
`SignalRRealtimeNotifier.SendEventAsync` built a list of target groups (role:X, perm:Y, user:N, station:N, device:G) and sent
with `Clients.Groups(groups)`. SignalR delivers one copy PER GROUP, so a connection that is a member of two or more target
groups gets the event two or more times. Since Phase 12 (SEC-002/003) every connection joins its role groups AND one perm: group
per permission (plus user: and device:), so any audience naming a role and a permission - or two permissions the user holds -
doubled the event. The Linux CI failure (every order event twice) was this; the old test's fixed-count wait
(`events.Count >= 5`) plus `ContainInOrder` passed locally only because the copies arrived late/unasserted.

Reproduced deterministically on Windows (RED, evidence `fpg-dupevents-red.log`):
- `OrdersApiTests.CreateSubmitAppendCancel_PublishesEveryEventToOtherTerminals` (now `Equal`, exactly once): 8 items, 3 too many.
- new `HubTests.Publish_ToAnAudienceTheConnectionMatchesSeveralWays_DeliversOneCopy_AndOthersGetNone`: 3 copies of one event.

## Fix
- `ConnectionTracker.ConnectionIdsInAny(groups)`: distinct connections that are members of any target group. The tracker is
  now the source of truth for membership: the hub tracks user: and device: groups too, tracks BEFORE joining a group, and
  `HubAccessRefresher` untracks BEFORE leaving one (so a revoked permission stops the stream at once).
- `SignalRRealtimeNotifier` takes `ConnectionTracker` and sends once with `Clients.Clients(connectionIds)`.
  `Everyone` still uses `Clients.All`. Authorisation semantics are unchanged (only members of a target group; station-bound
  kitchen screens are not in role:kitchen, so they still get only station events).
- Phase 17 sequencing: one sequence per event (stamped once in `PublishAsync`), one SyncMark broadcast per event, so
  duplicates never touched mark contiguity / `SequenceGapDetector`. No change needed.

## Tests
- `Support/HubConnectionExtensions.cs`: `SyncMarkWatcher` - bounded (10 s) poll + wait for the SyncMark with sequence >= the
  last event. Marks follow all copies of an event on the same connection stream, so after the mark no late copy can arrive.
- `OrdersApiTests...PublishesEveryEventToOtherTerminals`: waits (bounded) for the final "Table Available" event, then its mark,
  then asserts the five events `Equal` in order = exactly once, no fixed delay.
- `HubTests.Publish_To...`: audience naming the manager by role + permission + user + device -> exactly one copy, sequence
  equals the published one; a waiter in no target group gets zero.
- `KitchenApiTests.StationScreens_ReceiveOnlyTheirTickets...`: replaced the 300 ms settle delay by the mark barrier (station
  semantics asserted as before). Other `Task.Delay` uses are 50-100 ms polling loops with bounded counts; left as is.

## Rulings (ledger)
- R1: no client-side de-duplication. Event envelopes carry a Sequence, but it is per event for a restricted audience (not
  contiguous) and the clients have many handlers; adding ignore-if-seen to each is not trivial and would mask server bugs.
- R2: notifier constructor now requires ConnectionTracker (singleton already registered); no test constructs it directly.
- R3: a connection tracked but not yet in the SignalR group (microsecond window) only affects sends to tracker-derived sets,
  which is the intended source of truth.

## Results
- Api suite x3 (339 tests each): run1 Passed 339/0 failed (2m45s), run2 339/0 (2m38s), run3 339/0 (4m03s). Logs fpg-dupevents-api-run{1,2,3}.log.
- Client realtime filter (Realtime|Sequence|SyncMark|Notification|KitchenBoard): 33 passed. Desktop realtime filter: 2 passed.
- RED log: fpg-dupevents-red.log; targeted GREEN: fpg-dupevents-green-targeted.log.
