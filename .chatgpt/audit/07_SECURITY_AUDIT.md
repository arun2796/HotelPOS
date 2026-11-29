# Security audit

Source review verified authenticated-by-default API configuration, policy-based permissions, PBKDF2/identity design references, login rate-limiting middleware, JWT lifetime/signing-key validation, static-file path controls and file-store paths that call `Path.GetFileName`. No secrets are reproduced in these reports.

Confirmed security release concern: HPOS-002, NuGet reports a high-severity advisory for an API package and the build intentionally allows advisory warnings. HPOS-001 also blocks proof of signed update verification. Penetration tests, TLS/LAN configuration, token theft, physical key custody and production secret review were not performed.
