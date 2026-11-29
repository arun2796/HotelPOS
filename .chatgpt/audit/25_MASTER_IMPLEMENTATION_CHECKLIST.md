# Master implementation checklist

No remediation was implemented by this audit.

| Phase | Tasks | Acceptance criteria | Risk / complexity |
|---|---|---|---|
| A — release blockers | HPOS-001, HPOS-002 | Full suite green; key issuance/apply/update verified on clean Windows; no high/critical shipped dependency advisory | High / M |
| B — transaction recovery | HPOS-005 | Same-key bill-request retry after forced response loss returns original bill exactly once | High / S |
| C — platform stability | HPOS-003, HPOS-004 | All-screen WPF test identifies/renders every screen; Android API 26-34 foreground lifecycle tested | Medium / M |
| D — UAT | unverified flows | Two-terminal stock/payment races, printer failure, backup/restore, upgrade/rollback and role/device matrices evidenced | High / L |

Each implementation must add a targeted regression test and preserve database/API compatibility.
