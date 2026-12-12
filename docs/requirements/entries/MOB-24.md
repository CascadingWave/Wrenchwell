---
id: MOB-24
title: "Fast routine closeout: about 3 taps on a phone"
module: "Mobile (MOB)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md MOB-24; Module E line 54 (cmms-business-requirements Module E); Architecture Addendum v1 D16; ruling R-14; round R6"
parent: "WOM-03 (closeout levels), WOM-20 (failure data for unplanned only), WOM-28 (Completed and verification). Row MOB-24."
decisions: ["D1", "D16", "PD2", "PD15", "PD16", "R-14"]
owner-overlap: "MOB-24 owns the tap path and its measurement; WOM-03 owns levels; WOM-13 owns checklist steps; WOM-20 owns failure data; WOM-28 owns verification"
screens: ["scr-wom-execute", "scr-wom-closeout", "scr-wom-my-work"]
components: []
---

# MOB-24 - Fast routine closeout

## Requirement

Source row text (grounding_B2.md, MOB-24): "Fast routine closeout: a routine PM completes in a few taps, heavy detail only where D1 requires it. Working default: 3 taps for a routine closeout (accepted by the Orchestrator 2026-10-31, PR03); the real target is to be set with a practitioner". Priority Must, phase 1a, evidence SME:RT; RES 9; D1; PR03 8.6. Open: the target is to be set with a practitioner; Run 3 uses 3 taps as the working default (ruling R-14) and does not claim it is practitioner-validated.

Meaning in Run 3: routine PM generation is S3, so the rule is built and tested on work orders of closeout level routine created from a template (WOM-13). The path from the open order on scr-wom-execute to Completed is: tap 'Nothing found', tap 'Mark complete', tap 'Confirm'. There is no pre-selected finding (PD15): 'Nothing found' is an explicit one-tap finding that is stored as a finding, not as null. The 3-tap path is offered only at closeout level routine; a corrective (unplanned) type needs failure data (WOM-20) and the path is not offered; a safety-critical type shows exactly what is missing (signature, verification) in words, not only disabled buttons.

Reuse status: NET-NEW technician closeout panel and a tap-count harness; REUSE the Playwright `phone` project (Pixel 7, tag a test `@phone`, `frontend/playwright.config.ts`) and the 320 px rules in `frontend/src/styles/ww.css:263-285`; the audit writer (`Modules.Audit/AuditWriter.cs`) for workorders.workorder.completed; idempotent create/transition through `X-Client-Operation-Id` (`Api/Infrastructure/ClientOperations.cs`).

Decision: the confirmation is a deliberate tap (no swipe-to-complete); the record keeps who and when (occurred-at and recorded-at, WOM-42). Permission area: work_orders (execute to complete; edit for the office).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: the 3-tap path must still record who and when and must not be reachable by a stray swipe; the confirmation is a deliberate tap [V grounding_B2 MOB-24].
- Anil Raman [SME]: if closeouts say 'nothing found' 100 percent of the time he cannot see the signal; the explicit finding is stored, not null [V grounding_B2 MOB-24].
- Marcus Delacroix [INF]: heavy detail appears only where D1 requires it; required custom fields on the phone break the target and are asked at closeout only for types that need them (WOM-40).
- The real target is [U] until a practitioner sets it.

## Acceptance

### MOB-24-AC1: Three taps at closeout level routine (phone, 320 px)

- **Given** a routine-level order from a template, assigned to the signed-in technician, opened on a 320 px screen
- **When** they tap 'Nothing found', 'Mark complete' and 'Confirm'
- **Then** the order is Completed after exactly three taps counted by the Playwright harness, with no failure data requested, the finding 'nothing found' stored, who and when recorded, and workorders.workorder.completed audited

### MOB-24-AC2: Other levels do not get the shortcut

- **Given** a corrective (unplanned) order, and a safety-critical order missing its signature
- **When** the technician opens closeout
- **Then** the corrective order requires failure data (WOM-20) and does not offer the 3-tap path, and the safety-critical order lists what is missing (for example 'Signature needed', 'Verification by a different person') in words

### MOB-24-AC3: No stray completion (SME edge)

- **Given** the closeout panel on a phone
- **When** the user swipes, double-taps outside the buttons, or retries after a failed save
- **Then** nothing completes without the explicit Confirm tap, a retried confirm with the same client operation id completes once, and no pre-selected finding exists

### MOB-24-AC4: Permission and isolation (negative)

- **Given** a technician who is not assigned and cannot pick the order, a Read-only/Auditor, and a user of organization B
- **When** each tries to complete it
- **Then** the first two are refused (403, buttons absent or disabled with reason), organization B gets 404, and the order status is unchanged

### MOB-24-AC5: Slow link

- **Given** the connection drops at Confirm
- **When** the save fails
- **Then** the screen shows 'Not saved, no connection' with Retry, never 'Completed', the finding choice is kept, and exactly one transition exists after the retry

## Out of scope here

PM generation (S3, Module B), the practitioner-set tap target, the data-quality flag for all-nothing-found (WOM-46, not in Run 3), offline completion (Run 8).

## Open questions

- Practitioner-set target for each closeout level (source open question).

## Test notes

e2e (@phone): Playwright counts taps from 'open work order' to Completed; negative paths for other levels. backend: closeout level guard. api: 403/404. Evidence: timed tap count recorded, not claimed as validated.
