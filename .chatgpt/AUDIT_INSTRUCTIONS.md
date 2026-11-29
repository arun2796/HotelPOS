# HotelPOS audit instructions

Audit initiated 2026-11-29 against the user-supplied enterprise audit brief. Scope is read-only for application code and production data. Only `.chatgpt/` audit artifacts may be created or changed.

- Audit commit: `b2fedaf8e5ebdf490ec56a1dc1fb98cf835dc65f` (`jeeva`)
- Evidence standard: source, migrations, configuration, existing tests, and commands actually executed.
- Finding status: CONFIRMED only for directly evidenced behavior; SUSPECTED for source-grounded risks not runtime-reproduced; UNVERIFIED for blocked environmental checks.
- Do not treat prior phase claims or screenshots as verification.
- Never disclose secrets found in source/configuration. Redact values in reports.
