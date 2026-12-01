# Web/PWA audit

Web is a Blazor WebAssembly host served under `/app`; shared waiter/kitchen UI resides in `HotelPOS.Client.Shared`. API maps the framework files and an authenticated SignalR hub. The Client project passed 264/264 tests in this run.

No browser/device session was started. Service-worker caching, responsive layouts, offline recovery, browser console errors and accessibility at the requested viewport sizes are therefore not runtime-verified. The server-side high-severity vulnerable package remains a web-delivery production blocker (HPOS-002).
