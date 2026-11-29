# Desktop WPF audit

The WPF project targets `net10.0-windows`, uses MVVM/DI/SignalR and has dedicated tests. Existing test run: 488 passed, 5 failed, 2 skipped; four failed signing/update tests are HPOS-001 and the all-screen renderer timed out (HPOS-003). Two end-to-end/rendering tests are explicitly skipped because they require a running environment.

No claim is made that screens were visually inspected; no UI was launched or screenshot-captured in this session. DPI, keyboard, printing and live reconnect need manual evidence.
