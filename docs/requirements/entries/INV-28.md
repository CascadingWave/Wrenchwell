---
id: INV-28
title: "Cycle counts by count tier with blind counts and variance approval"
module: "Parts, inventory and purchasing (INV) - Counts"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-28; Runs/Run5/work/grounding_B.md section 1 INV-28, A2, DD4; grounding_A.md sections 1.4, 2.12; Addendum Run 5 D19, D7, D5, D21"
parent: "INV-28 (Module D). Round R4."
decisions: ["Addendum D19", "Addendum D7", "Addendum D5", "Addendum D21", "Addendum D24", "Addendum D29", "RS8", "RS10", "A2 (grounding_B)"]
owner-overlap: "INV-07 (criticality default for the tier), INV-08 (scan), INV-11 (adjust transaction), INV-10 (on hand), RPT-12 cycle-count accuracy (Run 6), MOB-12 (browser scan); offline counting is Run 8"
screens: ["scr-wiz-cycle-count", "scr-cnt-list", "scr-cnt-review"]
components: ["CountSheetService", "CountSheetStateTable", "CountVarianceRules", "CountScanInput (jsqr + typed entry)"]
---

# INV-28 - Cycle counts

## Requirement

Full source text (Module D, controlling): "**Cycle counts** by **count tier** (a frequency band set from part criticality, INV-07; not the asset criticality scale) on a schedule, by scan on the phone, with blind counts and a variance report that needs approval before adjustment. Approved variances post as adjust transactions with a reason (INV-11)."

Screens: scr-wiz-cycle-count (EXISTS, SCR-WIZ-009, `design/ui-spec/scr-wiz-cycle-count.html`, 4 steps, route `/counts/new/step/:n`, extended), scr-cnt-list (sheets by state, tier, storeroom, due date), scr-cnt-review (variance approval and post). Permission area: inventory.count to count and to approve a variance (the inventory area has no approve verb; the Supervisor baseline holds inventory.count and the rule is that the approver is a different person than the counter, D23). Sensitive action: inventory.adjust. Phone layout at 320 px for counting.

REUSE (confirmed paths): wizard shell `frontend/src/app/shell/wizard/`; camera decode `jsqr 1.4.0` and the scan route resolver `GET /scan/resolve` extended to part and bin codes in R1 (`backend/src/Wrenchwell.Api/Endpoints/LabelEndpoints.cs:38`, D21); the stock ledger and `adjust` transaction (D5); numbering kind count_sheet (CNT-, 6 digits, M063/M064 re-add, grounding_A 2.13); rule data for thresholds and tier cadences; Worker job pattern (`ReminderJobs.cs`) for scheduling sheets. NET-NEW: `count_sheet` and `count_line` (M064), the state table, tier schedule rule set, `CountVarianceRules`, the three screens. Grounded by search: cycle count (mockup only).

State table, count sheet (Planned > In progress > Submitted > Approved | Rejected > Posted | Cancelled): Planned to In progress (inventory.count, snapshot taken), In progress to Submitted (counter submits), Submitted to Approved or Rejected (approver is not the counter; Rejected returns lines for recount), Approved to Posted (posts `adjust` transactions linked to the sheet), Planned or In progress to Cancelled. Events: `inventory.count.planned`, `.started`, `.submitted`, `.approved`, `.rejected`, `.posted`, `.cancelled`; `inventory.stock.adjusted` for each posted line.

Decisions (Addendum D19, D7): the count tier is a separate band that defaults from part criticality (parts without a bill of materials default to tier C; criticality derives from the BOM, A2); cadences A monthly, B quarterly, C yearly and the variance thresholds (absolute and percent) are rule data, orchestrator defaults, to confirm (RS10); counts are blind by default (the system quantity is hidden from the counter); the system quantity is snapshotted at start and movements after the snapshot are netted when posting, never lost; a variance over the threshold needs approval by a person other than the counter, holding `inventory.count` (amendment A2) and audited as `inventory.count.variance_approved` (amendment A1); no count freeze in 1.0; offline counting is Run 8.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: a blind count shows only the part and bin; showing the system quantity teaches people to confirm, not count [V grounding_B INV-28].
- Gwendolyn Hebert [SME]: a counter must never approve their own variance; no adjustment posts without approval [V].
- Rosalie Thibodeaux [SME]: counting is done on a phone in the aisle, one part at a time, with typed entry as the fallback for a dirty label [INF].
- Count tier is a frequency band by part criticality, not the asset criticality scale [V PR03 3.1].
- Movements during the count (issues and receipts after the snapshot) are reconciled by netting; a freeze is not built [SME].
- Roles, audit, retention: RS. Count sheets and the adjust transactions are retained, never purged (D25, RS8).

## Acceptance

### INV-28-AC1: Plan counts by tier

- **Given** parts in tiers A, B and C and the cadence rule data
- **When** the scheduling job runs on the first of the month
- **Then** tier A parts due that month appear on a Planned sheet per storeroom with `inventory.count.planned` audited with actor kind rule, a tier is never taken from the asset criticality scale, and an ad hoc sheet can also be created by hand

### INV-28-AC2: Blind count hides the system quantity

- **Given** a count sheet In progress
- **When** a counter opens a line in the wizard or the API
- **Then** the system quantity is absent from the screen and from the response, only part, description, bin and unit are shown, and the snapshot is stored server-side

### INV-28-AC3: Count by scan or typing on a 320 px phone

- **Given** scr-wiz-cycle-count at 320 px
- **When** a counter scans a bin or part label with the camera, or types the part number, and enters a quantity
- **Then** the line is saved once, the screen has no horizontal scroll, typed entry works when the label is unreadable, and an unknown or other-organisation code answers the same 404

### INV-28-AC4: Variance within threshold and over threshold

- **Given** thresholds of 2 units and 5 percent in rule data, and counted differences of 1 unit and 9 units
- **When** the sheet is Submitted
- **Then** the 1-unit line is marked within tolerance, the 9-unit line is flagged and needs approval, and the variance report shows system, counted, difference and value (value only with view_costs)

### INV-28-AC5: Variance approval by a different person (negative)

- **Given** a Submitted sheet and a counter who also holds the approval permission
- **When** the counter approves it, then a Supervisor other than the counter approves
- **Then** the first is refused with a stable error code and audited, the second is accepted, and the exception for small sites is not available for counts

### INV-28-AC6: Reject and recount

- **Given** a Submitted sheet with a flagged line
- **When** the approver rejects with a reason
- **Then** the sheet is Rejected, the flagged lines are returned for recount with a recount flag, a second count replaces the first without deleting it, and `inventory.count.rejected` is audited

### INV-28-AC7: Posting adjusts stock through transactions

- **Given** an Approved sheet with a line counted 3 under the system quantity
- **When** the sheet is posted
- **Then** one `adjust` transaction of -3 linked to the sheet and the line is appended with a reason and actor, the balance is the ledger sum, `inventory.count.posted` and `inventory.stock.adjusted` are audited, no quantity is edited directly, and a second post request does nothing

### INV-28-AC8: Movements after the snapshot are netted

- **Given** a count started with a snapshot of 10, a counted result of 8, and an issue of 2 recorded after the snapshot
- **When** the approved sheet is posted
- **Then** the adjustment is 0 (counted 8 equals 10 - 2), the issue is not lost, and a counted 7 would post -1

### INV-28-AC9: Adjustment cannot bypass approval (negative)

- **Given** a sheet In progress or Submitted
- **When** a caller tries to post it, or to call the adjust endpoint with the sheet's quantities
- **Then** the post is refused with 409, and a direct adjust needs inventory.adjust with a reason and is not linked to the sheet

### INV-28-AC10: Isolation, site and permission (negative)

- **Given** a user of organization B, a Planner with inventory.view only, and a sheet for a storeroom of Site B read by a Site A user
- **When** each requests, counts or approves it
- **Then** B and the Site A user get 404 with the missing-record body, the Planner gets 403, and nothing is stored

### INV-28-AC11: Idempotent line save and post

- **Given** a count line save and a post sent twice with the same X-Client-Operation-Id
- **When** the second request arrives
- **Then** the first result is returned and one line and one adjustment exist

## Out of scope here

Offline counting and accept-at-sync (Run 8); count freeze; Code128 camera decode (typed entry is the fallback, D21); AI changing any stock figure; accuracy KPIs (RPT-12, Run 6); consumables bulk rule (A17).

## Open questions

- Count cadences A monthly, B quarterly, C yearly and the variance thresholds are orchestrator defaults, to confirm with a practitioner (RS10).
- Whether a recount may be done by the same counter (lean: allowed, but the second count is also hidden from the first).

## Test notes

unit: variance rule with exact decimals, netting arithmetic, tier cadence. structural: state table matches SQL CHECK, events registered, blind field absent from the counter contract, no DELETE grant, migration lock entry. integration: blind response shape, counter-approver refusal, reject and recount, post idempotent, netting with a parallel issue, cross-tenant and site 404, isolation classes with negative controls for `count_sheet` and `count_line`. e2e (desktop plus 320 px phone): start, count by typing and by the scan fallback, submit, approve as another user, post. frontend unit: wizard steps, blind display, no horizontal scroll check. Not walked: real phone camera and real label damage (owed human check).

## Closure

Resolved in Run 5 R4: count sheets (CNT-) tier A/B/C or ad hoc, blind by default and enforced at the API (a counter never sees a system quantity, K230); 4-step wizard usable at 320 px; submit, review with variances, approve or reject by a count holder who counted no line (409 approver_is_counter, also in the database), recount rounds, over-threshold waiver note; post writes one adjust row per non-zero variance with source count_line and reason "Count variance", idempotent; cancel with reason; the InventoryCountPlanJob plans tier sheets per period with a per-org lock and sends inventory.count_due (K231, K232).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
