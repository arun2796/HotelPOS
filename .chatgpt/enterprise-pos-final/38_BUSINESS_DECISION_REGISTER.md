# 38 Business Decision Register

Rule (spec §32, G10): where the owner has not decided, implement the **default** below (safest, backward-compatible),
make it a setting where cheap, and keep this row "DEFAULTED" until the owner confirms. Implementers must not invent
other policies; add a new row instead.

| ID | Question | Default implemented | Setting key (if any) | Source | Status |
|---|---|---|---|---|---|
| BD-01 | When are a group's chairs released: at payment or at departure? | At payment chairs go **PaidSeated** (still blocked); "Mark departed" (or auto after `Floor.PaidSeatedReleaseMinutes`=15) frees them, to **Cleaning** if `Floor.CleaningRequired`=false → straight to Free | `Floor.ReleaseChairsOn`=Departure, `Floor.PaidSeatedReleaseMinutes`=15, `Floor.CleaningRequired`=false | TC6, TC8, FLR-004 | DEFAULTED |
| BD-02 | How long may an unsent server draft (locked chairs / bill letter) hold chairs? | 20 min idle, then auto-release by background service | `Floor.DraftHoldMinutes`=20 | FLR-012, TC7 | DEFAULTED |
| BD-03 | Joined tables after the group leaves | Group closes at departure; member tables return to independent capacity automatically | — | MT8, FLR-006 | DEFAULTED |
| BD-04 | After payment, what happens to open KOTs? | Untouched. Only **Ready** tickets close as "settled handover"; New/Preparing stay on the KDS until Ready + pickup/handover | — | BIL-001, KIT-002 | DEFAULTED |
| BD-05 | Who may confirm pickup? | Waiter or Manager (`kitchen.pickup`); never Admin/Cashier/Kitchen. Takeaway/delivery counter handover: Cashier or Manager via `kitchen.handover`, audited | `Kitchen.AllowCounterHandover`=true | KT4, KIT-003 | DEFAULTED |
| BD-06 | Drawer model | Per-cashier accountability: payment attributed to the shift **of the signed-in cashier on that terminal**; no shift → payment refused | `Cash.SharedDrawer`=false | PS3, SHF-002 | DEFAULTED |
| BD-07 | Shift required for UPI/card/other? | Yes, every method needs an open shift of the collecting cashier; Manager override permission `payments.noshift` records an audited exception | `Cash.RequireShiftForNonCash`=true | PS3, SHF-003 | DEFAULTED |
| BD-08 | Refund after day-end | Allowed; posts to the **refund's** business day and current shift as an adjustment; closed day/shift reports never change | — | PS5, SHF-005 | DEFAULTED |
| BD-09 | Sales recognition date for reports | Sales = invoice (finalize) business day; collections = payment business day; GST = invoice date | — | RPT-002/003 | DEFAULTED |
| BD-10 | Invoice number issued at | Keep current: at Finalize/Print bill (statutory invoice), pre-payment "bill" preview carries no invoice no. Walk-out after finalize → Void with reason (number retained, shown as cancelled) | — | BL2, BIL decisions #1 | DEFAULTED — confirm with owner's CA |
| BD-11 | Invoice number reset | Keep current (calendar year) until owner/CA confirms financial-year reset | `Billing.InvoiceResetPeriod`=Calendar | BIL-008 | DEFAULTED — confirm with CA |
| BD-12 | Split rounding | Each split part is its own invoice with its own round-off (current) — parts must sum to the **rounded** parts; original total recorded for audit | — | BL3 | DEFAULTED |
| BD-13 | Discount stacking / caps | One item-level + one bill-level discount allowed; predefined discounts obey the cashier % cap; above cap needs manager approval | `Billing.CashierDiscountCapPercent` (existing) | BIL-005 | DEFAULTED |
| BD-14 | Inter-state supply / IGST | Restaurant service is intra-state: no place-of-supply override in UI; if a legacy bill is inter-state, invoice prints IGST to match GSTR-1 | — | BIL-006 | DEFAULTED |
| BD-15 | Packaging charge tax | Keep current (taxed at item rate as composite supply) | — | BL1 | DEFAULTED — confirm with CA |
| BD-16 | Partial-payment correction | Manager-approved payment reversal on a Finalized (not Settled) bill; cash reversal hits the current shift | `payments.reverse` | BIL-002 | DEFAULTED |
| BD-17 | Android cashier scope | Android = Waiter, Kitchen, Manager monitoring; **no payment collection on Android** in this effort (desktop is the cashier terminal). Revisit after UAT | — | BIL-010, RL3 | DEFAULTED — ask owner |
| BD-18 | Quick Bill (counter sale without KOT) | Supported only for items with `RequiresPreparation=false`; mixed orders still raise KOT for prepared items | — | CA1, BIL-009 | DEFAULTED |
| BD-19 | Stock units per portion (old DEC-1) | Keep 1 count per portion. Optional `StockUnitsPerPortion` column default 1, no UI until owner asks | — | ST1, STK design | DEFAULTED |
| BD-20 | Sold-out vs tracking off (old DEC-2) | Separate flags: `ManuallyUnavailable` (switch) independent of stock count; refill/correction never re-enables a manually switched-off dish | — | ST2, STK-004 | DEFAULTED |
| BD-21 | Cancelled/wasted food and stock | Cancel before preparation → restock. Cancel during/after preparation → no restock, ledger row `Wasted`/`PreparedCancelled`. Kitchen may choose "Restock" only for unprepared items | — | ST5, STK-001/002 | DEFAULTED |
| BD-22 | Blank tax on import | Use `Billing.DefaultTaxId` setting; import refuses rows with blank tax when no default is configured | `Billing.DefaultTaxId` | STK-006 | DEFAULTED |
| BD-23 | Desktop sidebar | Adaptive: expanded 232 DIP, compact rail 68 DIP below 1280 logical px wide, user toggle remembered (supersedes earlier fixed 196 px) | client setting `Shell.SidebarCompact` | UX2 | DEFAULTED — new spec overrides old owner choice |
| BD-24 | Business-day cut-off / timezone | Keep 04:00 cut-off; make timezone explicit `Asia/Kolkata` setting instead of server-local | `Business.TimeZoneId`=Asia/Kolkata | RPT-010, SHF | DEFAULTED |
| BD-25 | Variance / pay-out thresholds, blind count | Keep current values (₹100 variance approval, ₹1000 pay-out approval); blind count off; variance posts a `CashAdjustment` record | existing | SHF-007 | DEFAULTED |
| BD-26 | Outstanding invoices at day-end | Must be settled or voided, or explicitly carried over by manager (recorded on day close) | — | RPT-007 | DEFAULTED |
| BD-27 | Legacy `/api/orders/merge` | Kept one release as a thin wrapper over the new consolidation command (with the same safety rules), then 410 | — | MT9, FLR-015 | DEFAULTED |
| BD-28 | Equal-share order split | Removed from order split (it rewrote real items). Equal split lives only in **bill** split | — | FLR-009, STK-011 | DEFAULTED |
| BD-29 | Chair release after payment (supersedes the automatic part of BD-01) | **OWNER DECISION.** Chairs are released ONLY by an explicit "Departed" (authorised waiter, cashier or manager; or Release chair / cancel / void). There is NO automatic release of a paid party, no 60 s sweep and no reminder. `Floor.PaidSeatedReleaseMinutes` is kept only so old settings load; it is no longer used or shown. Draft-hold expiry (BD-02) stays for UNORDERED (unsent) drafts only and never releases chairs of a party that has sent an order or paid | `Floor.PaidSeatedReleaseMinutes` (inert) | FLR-004, final gap closure | OWNER DECIDED |
| BD-30 | Seating customers on a table that has chairs | **OWNER DECISION.** Every seating path goes through the chair-based workflow (SeatParty). The old keypad `POST api/tables/{id}/occupy` and "seat reservation" without named chairs are adapters: they allocate the lowest free chairs, one per guest, and refuse with a "not enough free chairs" message when there are fewer. Only a table with no active chairs is still flagged Occupied the old way | — | FLR-002 | OWNER DECIDED |
| BD-31 | Reservation chair hold | A booking's chairs become Reserved when its window opens (start within 60 min) via a server job every 30 s, and are freed on cancel, no-show, seat and overdue. Multi-table reservations are NOT in the approved scope (one table per booking) | `ReservationGraceMinutes` | FLR-018 | DEFAULTED |
| BD-32 | Waiting-list promotion | `POST api/reservations/waitlist/promote/{tableId}` seats the longest-waiting party whose size fits the table's free chairs; no automatic seating | — | FLR-019 | DEFAULTED |

## Carried-over open items (from desktop-android-transformation)
- JWT signing-key rotation (`.tokcache.json` in history) — needs owner approval (G7). Not done automatically.
- Local-network rule strictness (single-label/.local names count as local) — keep; documented in 27.
- docs/ops/12 vs import test conflict — resolved in Phase 11 (STK-010).
