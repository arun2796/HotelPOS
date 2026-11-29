# Test coverage audit

Executed command: `dotnet test HotelPOS.sln --no-restore --logger "console;verbosity=minimal"` on SDK 10.0.300. Outcome: exit code 1; Domain 441/447, Client 264/264, Desktop 488/495 (2 skipped), Application 345/350, API 245/248. Failures deduplicate to HPOS-001 and HPOS-003.

The suite includes domain, application, API, desktop and client tests, including API/SignalR tests. It does not replace physical hardware, clean-machine installer, visual, Android-device, backup-restore or authorized multi-terminal network verification.
