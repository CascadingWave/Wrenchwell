---
id: PMS-23
title: "Two inspection tiers (pre-use check and periodic inspection)"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md row PMS-23 (decision PD17); grounding_A.md sections 4 and 5; Addendum v1 D21"
parent: "PMS-23 (Module B). Evidence Panel Review 03 (Walter, Rosalie, Terrence). Round R5."
decisions: ["Addendum D21", "PD17", "D4", "DE4"]
owner-overlap: "WOM-50 (periodic tier tracker), PMS-24 (routes), checklists (Run 3), WOM-47 (out of service hand-off), PEN-31 operator role"
screens: ["scr-ins-tracker-list", "scr-ins-tracker-detail"]
components: []
---

# PMS-23 - Two inspection tiers (pre-use check and periodic inspection)

## Requirement

Full source text: "Two inspection tiers per asset class: a frequent or pre-use check (daily or per shift) and a deeper periodic check (monthly to annual). Pre-use and per-shift checks are one quick checklist screen, stamped with the signed-in user and time, with no work order unless a defect is found; a defect creates a work order automatically (accepted by the Orchestrator 2026-10-31, PD17; practitioner confirmation by a fleet or safety person still advised). For fleet, the driver report is certified before the vehicle runs."

Screens: scr-ins-tracker-list ("checks due now" and not-done rows), scr-ins-tracker-detail (history per asset). The single-screen checklist reuses the existing checklist execution; no new screen id is registered for it [U, see conflicts]. Permission area: scheduling.view to read the tracker; the operator or driver role submits through its existing execution permission, and cannot edit a PM (needs scheduling.edit).

REUSE: `app.checklist_template` (kind `inspection`) with versions and steps, the work order creation routine for the defect order, `OperatorDriver` role in `TenantProvisioning`, server time of record with device time (DE4). NET-NEW: the tier on PM kinds (D21): tier 1 recurs per use day in the site calendar and creates NO order, tier 2 is a normal PM; the "check due" tracker row; the missed-check display. Audit: `scheduling.inspection.performed` and `scheduling.inspection.failed` (tier carried in the event), `scheduling.inspection.due` for a due tier 1 row.

Decision: submissions are immutable (corrections by addendum, original visible); an all-pass submission creates no order; any fail creates exactly one linked corrective order, deduplicated per submission, with an optional out-of-service hand-off (WOM-47) per D2. A missed shift displays "not done" with no automatic order. "Per shift" is per use day in the site calendar in 1a. Stamps show site-local time with the server time stored. RS (retention): regulated inspection records are sealed and never purged.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: one screen, no work order unless something is wrong [V PD17].
- Walter Fontaine [SME]: a missed check is visible, never auto-filled [V].
- Terrence Boudreaux [SME]: the driver report is certified before the vehicle runs; the core only provides the hook [V].
- The per-shift definition is [U] until shifts exist; lean per use day.

## Acceptance

### PMS-23-AC1: All-pass check

- **Given** an operator on a 320 px phone and a pre-use checklist
- **When** every item is passed and the check is submitted
- **Then** it is stamped with the user and site-local time, server time is stored, and no work order is created

### PMS-23-AC2: Defect creates one order

- **Given** a failed item
- **When** the check is submitted and double-tapped
- **Then** exactly one corrective order exists, linked to the submission and asset, and `scheduling.inspection.failed` is audited once

### PMS-23-AC3: Missed check is visible (negative)

- **Given** a use day with no submission
- **When** the tracker is opened
- **Then** the row shows "not done" for that day, no order is created automatically, and nothing is back-filled

### PMS-23-AC4: Role limits and addendum

- **Given** an operator role and a submitted check
- **When** the operator tries to edit a PM, and later corrects a submission
- **Then** the PM edit is refused, the correction is made only by addendum with the original visible

### PMS-23-AC5: Time zone and isolation

- **Given** an asset at a site in another time zone and a user at a different site
- **When** the check is submitted and the other user requests the submission
- **Then** the stamp shows the asset site's local time, and the request answers 404

## Out of scope here

Fleet driver-report certification (pack); shift definitions (PLN-03 later).

## Open questions

- Per-shift cadence definition. Screen id for the checklist screen.

## Test notes

backend: no-order on pass, dedupe on fail, immutability. e2e: @phone one screen.

## Resolution (Run 4)

- Evidence: Run 4 round R5 (R5a backend, R5b frontend, R5c two-person seal and pre-use corrections; the R5 commit) on branch feature/20261104-wrenchwell-run4. Two tiers: periodic inspections (WOM-50 tracker) and pre-use checks (PM kind inspection_preuse, one cycle per working day of the site calendar, no work order unless a defect). Pre-use submit (scr-chk-inspection-record layout): stamped with user and server time, all-pass creates no order, any fail creates exactly one corrective order (idempotent on the submission), supervisor notified; each submission is also an inspection record instance (fork K98) so corrections are addenda by another person with the original visible; missed days shown as Not done; the Operator submits with the new least-privilege verb checklists.execute at the asset's site (Q4/K81, RS) and cannot edit PMs or read the tracker; site-local day boundary. Tests: PreuseCheckTests, Run4RoundR5Tests; vitest ins-r5b; E2E run4-r5 (desktop and 320 px).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
