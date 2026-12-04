# fpg-cihang: Desktop test hang (GitHub Actions "Windows desktop (WPF)" hit 45 min, run 47334379893)

Branch `fpg/cihang` (worktree `HotelPOS-fpg-cihang`, from b5d554d).

## Root cause (reproduced locally in Release, same as CI)

A WPF start-up deadlock between test classes that xunit runs in parallel. It is not a lingering testhost and not a leaked
foreground thread: every test thread is already a background thread or is joined.

Reproduction: `dotnet build src/HotelPOS.Desktop -c Release`, then `dotnet test tests/HotelPOS.Desktop.Tests -c Release`.
After about 4 minutes two render tests had failed with `Rendering timed out after 180s while executing 'startup' ... Completed 0 pass(es)`
and the rest of the render tests were queued behind them (`fpg-cihang-repro-hang.log`, killed after 507 s; only my own PIDs were stopped).
While it was stuck I took `dotnet-stack report` of the testhost (`fpg-cihang-stack-hang1.txt`). Three threads are blocked on each other:

| Thread | Where it is stuck |
| --- | --- |
| shared WPF UI thread (`ScreenRenderingTests.EnsureApp` -> `App.InitializeComponent`) | waiting for the BAML schema-context lock in `WpfSharedBamlSchemaContext.GetKnownXamlType` |
| private STA thread of `FlowDocumentRendererTests.Kot_RendersOnNarrowPaper` | inside `ContentPresenter..cctor` -> `ItemsControl..cctor` (holds the ContentPresenter static-constructor lock), blocked on the schema-context lock in `GetKnownXamlType` |
| private STA thread of `LayoutAuditTests.Find_...` | holds the schema-context lock inside `Create_BamlProperty_ContentPresenter_RecognizesAccessKey`, which needs the `ContentPresenter` static constructor held by the thread above |

The LayoutAudit and FlowDocument threads take the BAML schema-context lock and the `ContentPresenter` static-constructor lock in opposite
orders (the UI thread queues behind the same lock), a classic cross-thread WPF first-use deadlock. It needs the first use of WPF to happen on several threads at once. xunit starts every
test class in parallel, and three classes of this assembly (`ScreenRenderingTests`, `FlowDocumentRendererTests`, `LayoutAuditTests`) each bring WPF up on their own thread.
So it is a race: it passes on a fast machine most of the time (hence "2-4 min locally"), and hangs when the timing lines up (the two earlier local "full run hung once" / "testhost would
not exit" observations in fpg-uiwin-notes.md; the single `ScreenRenderingTests.AllScreens_...` 180 s timeout in fpg-wave2-notes.md).

Why CI reached 45 minutes instead of failing quickly: once the UI thread is wedged, every later `RunOnUiThread` call queues behind it and waits
its own full 3-minute timeout in turn (about 20 render/matrix/FinalWin tests x 3 min = 60 min). `--blame-hang-timeout 10m` never fired because each test only ran 3 minutes.

## Fix

1. `tests/HotelPOS.Desktop.Tests/Support/AssemblyInfo.cs`: `[assembly: CollectionBehavior(DisableTestParallelization = true)]`.
   Test classes now run one after the other, so WPF is only ever brought up from one thread at a time. This removes the deadlock for good
   (all other classes are fast view-model tests; the cost is about a minute on a quiet machine, see runs below). Not a skip: all 734 cases still run.
2. `ScreenRenderingTests.cs` (`WpfUiThread`): the fixed 180 s wall-clock timeout per render body is replaced by a progress watchdog.
   A body is only declared hung when the dispatcher has completed no operation for 3 minutes (`Dispatcher.Hooks.OperationCompleted`), with a 25 minute hard cap.
   A slow software-rendering CI machine can therefore no longer fail a healthy test (it used to hit 180 s once on a slow machine).
   If a body does time out, the UI thread is marked wedged and every following render test fails fast with an explicit message instead of waiting out its own timeout
   (the cascade that ate the 45 minutes). The `ManualResetEventSlim` is no longer disposed under a still-running abandoned body.
3. `LiveFlowScreenshots.RunOnUiThread` (opt-in live capture, skipped in CI): its STA thread is now `IsBackground = true` so a timed-out capture cannot keep the test host alive.
4. `.github/workflows/ci.yml`: every test step has `timeout-minutes: 20`; the Desktop test step runs with `--blame-hang-timeout 10m` plus
   `-- RunConfiguration.TestSessionTimeout=1080000` (18 min vstest session cap, so a stuck run fails with a message before the step cap). The 45-minute job limit is unchanged.

Rulings: product code was not changed (no product timer or thread leaks was found: all product background threads are `IsBackground`, the testhost does exit after the suite).
No test was skipped, weakened or deleted. The shared UI thread stays a background thread, so no assembly cleanup is needed for process exit.

## Proof (Release, same commands as CI, machine shared with other agents)

| Run | Log | Result | Wall time of `dotnet test` (incl. incremental build) |
| --- | --- | --- | --- |
| 1 | `fpg-cihang-run1.log` | 732 passed, 2 skipped, 0 failed | 190 s (test duration 3 m 1 s) |
| 2 | `fpg-cihang-run2.log` | 732 passed, 2 skipped, 0 failed | 280 s (test duration 4 m 34 s) |
| 3 | `fpg-cihang-run3.log` | 732 passed, 2 skipped, 0 failed | 280 s (test duration 4 m 31 s) |

The 2 skips are the opt-in live-API flow and the HOTELPOS_E2E outage test. In each run `dotnet test` returned right after the last test and no
`testhost.exe` of this worktree remained. Runs 2 and 3 were slower only because other agents were building/testing at the same time.
Client (bUnit) tests, run with the same extra arguments as the Desktop step (also proves the `-- RunConfiguration.TestSessionTimeout=1080000` syntax): 490 passed, 0 failed, 0 skipped, exit 0, 321 s wall (`fpg-cihang-client.log`; the Client project has no WPF and no shared timer helper with the Desktop tests).

Files: `fpg-cihang-repro-hang.log` (+ `.meta`), `fpg-cihang-stack-hang1.txt`, `fpg-cihang-run{1,2,3}.log/.meta`, `fpg-cihang-client.log`.
Diagnostic tool: `dotnet-stack` installed to `C:\a-personal\Project\hotelpos-cihang-tools` (outside the repo).

Not verifiable here: the real windows-latest runner (a push of this branch is needed to see the green job).
