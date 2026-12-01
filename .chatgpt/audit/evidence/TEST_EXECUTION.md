# Test execution evidence

## Command

```powershell
dotnet test HotelPOS.sln --no-restore --logger "console;verbosity=minimal"
```

Working directory: `Restaurant_Pos/`. Environment: Windows, .NET SDK `10.0.300`; completed with exit code `1`.

## Result summary

| Project | Passed | Failed | Skipped | Total | Notable outcome |
|---|---:|---:|---:|---:|---|
| Domain | 441 | 6 | 0 | 447 | All failures ECDSA PKCS#8 private-key import. |
| Client | 264 | 0 | 0 | 264 | Passed. |
| Desktop | 488 | 5 | 2 | 495 | Four signing/update tests fail with same ECDSA exception; all-screen render test timeout. |
| Application | 345 | 5 | 0 | 350 | All failures ECDSA PKCS#8 private-key import. |
| API | 245 | 3 | 0 | 248 | Two licence and one update-manifest test fail with same ECDSA exception. |

Totals: 1,783 passed; 19 failed; 2 skipped; 1,804 executed/not-skipped tests. Failures map to HPOS-001 (18) and HPOS-003 (1).

## Build/analyzer observations

- NU1903: `Microsoft.AspNetCore.Components.WebAssembly.Server` 10.0.13 has a high severity advisory (HPOS-002).
- NU1902: AngleSharp 1.3.0 advisory is reported from the client test project.
- Android build emits nullable dereference and API-availability warnings around `MainActivity` and `BackgroundAlerts` (HPOS-004).

No test output is treated as proof of physical hardware, browser, device or production behavior.
