---
id: WOM-20
title: "Failure data captured on corrective closeout"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-20; cmms-business-requirements.md line 77; Architecture Addendum v1 D1; round R6"
parent: "Row: 'On corrective closeout, failure data is captured ...' Open-question cell: D1; minimum required set and starter lists to be set with a practitioner."
decisions: ["D1", "PD2", "RES 11", "Q6"]
owner-overlap: "WOM-20 owns failure data and the failure lists; WOM-03 owns the closeout level; WOM-12 makes failure per asset line; WOM-19 owns the failure-occurred-at field"
screens: ["scr-wom-closeout", "scr-wom-execute"]
components: []
---

# WOM-20 - Failure data

## Requirement

Source row text (grounding_B1.md, WOM-20): "On corrective closeout, failure data is captured: observed failure, cause, mechanism where used, failed component, how detected, remedy. Failure coding is Must for unplanned work types (corrective, breakdown); routine closeout stays minimal and has no failure coding (accepted by the Orchestrator 2026-10-31, PD2). Lists are admin-managed and scoped by asset class; the product ships starter lists, and where an asset class has none a short generic list plus 'other' with capped free text is the fallback. The number of failure fields shown at closeout is capped (admin-set), and the minimum required set is to be set with a practitioner. AI suggestions (Module I) are never pre-filled and never bulk-accepted. Free text is length-capped." Priority Must, phase 1a, evidence RES 11; CMP 1/4 explicit (Fiix); SME:AR; PR03 4.2, 7.7.

Reuse status: REUSE the config list mechanism (`app.config_list` / `app.config_list_value`, seeded from `Modules.Config/Seed/baseline-config.json`; list kinds include reason and category; a list value is stored as its code). NET-NEW: the failure lists (observed failure, cause, mechanism, component, detected by, remedy), their scope by asset class (`asset_class`, REUSE the master), starter seed, and the `work_order_failure` record per asset line (WOM-12). There is no failure code in the codebase today (grounding_A section 1).

Decision: the minimum required set is observed failure, cause, failed component, how detected and remedy (the seed in the row's own acceptance); mechanism is optional where used. Decision: no AI suggestion is built in Run 3, so nothing is pre-filled. Decision: 'other' free text is capped (lean 200 characters) and flagged for list review.

Screens: failure section of scr-wom-closeout (only when the type's closeout level is breakdown or higher and the work is unplanned); entry fields reachable from scr-wom-execute. Permission area: work_orders (edit); list administration under work_orders.administer.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: 300-code lists give random picks; 'other' free text must be capped and reviewed [V grounding_B1 WOM-20].
- Rosalie Thibodeaux [SME]: the admin cap on visible failure fields protects the 3-tap target; the minimum set is unresolved [V grounding_B1].
- Anil Raman [INF]: failure is stored per asset line, with failure-occurred-at from WOM-19.
- Marcus Delacroix [INF]: a routine closeout stores no failure record, and the absence is explicit, not an empty row.

## Acceptance

### WOM-20-AC1: Corrective order requires failure data

- **Given** a corrective order (closeout level breakdown) on scr-wom-closeout
- **When** the technician tries to complete without observed failure, cause, failed component, how detected and remedy
- **Then** completion is refused with each missing field named inline, and once all are chosen from the lists the order completes and one audit event workorders.workorder.failure_recorded is written

### WOM-20-AC2: Routine closeout asks nothing

- **Given** an order whose type maps to closeout level routine
- **When** the technician completes it
- **Then** no failure field is shown or required, and no failure record is created

### WOM-20-AC3: Class without a list falls back (SME edge)

- **Given** an asset class with no failure lists
- **When** closeout opens
- **Then** the short generic list plus 'other' is shown, 'other' free text over the cap is refused with an inline message, and entries using 'other' are flagged for list review

### WOM-20-AC4: Permission and tenant isolation (negative)

- **Given** a Read-only/Auditor, a user without work_orders.edit, and a user of organization B
- **When** each tries to write or read failure data of an order
- **Then** the first two are refused (403), organization B gets 404, and an asset class list of another organization is never offered

### WOM-20-AC5: Phone, 320 px

- **Given** a technician on a 320 px screen at corrective closeout
- **When** they pick five values and save on a slow link that fails once
- **Then** each field is a tappable list of at least 44 px rows, the picked values are kept, 'Not saved' with Retry appears, and one failure record exists after the retry

## Out of scope here

AI suggestions (Module I), practitioner-set required minimum, failure analysis reports, importing failure history.

## Open questions

- The visible-fields cap value and the minimum set: to be set with a practitioner.

## Test notes

backend: required set by level and planned/unplanned, fallback list. api: 403/404. isolation: `work_order_failure` class with negative control. e2e (@phone): five picks at 320 px.
