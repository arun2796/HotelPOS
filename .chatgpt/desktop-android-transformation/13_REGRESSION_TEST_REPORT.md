# 13 Regression Test Report
## Baseline @ `8a758a1` (before any change)
Evidence: `evidence/baseline-test.utf8.log`, `evidence/api-baseline.log`, `evidence/trx/*.trx`.
| Suite | Passed | Failed | Notes |
|---|---|---|---|
| Domain.Tests | 448 | 0 | |
| Client.Tests | 268 | 0 | bUnit; AngleSharp 1.3.0 moderate advisory (test-only) |
| Api.Tests | 265 | 2 | BL-1, BL-2 (see 05). In the parallel sln run 44 failed — contention, not reproducible |
| Application.Tests | pending | | first run hung >10 min |
| Desktop.Tests | pending | | WPF `wpftmp` InitializeComponent errors seen in sln-level build (known glitch per memory) |
