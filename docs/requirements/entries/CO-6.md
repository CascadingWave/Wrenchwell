---
id: CO-6
title: "Carry-over: demo steps and cards, docs updates, form-key re-base, seed with Supervisor and approval rule, bundle budget"
module: "Platform - Run 4 hardening"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Architecture Addendum Run 4 D26 and section 5 R8; W/grounding_A.md sections 6 and 8; W/grounding_C.md carry-over table and Run 3 not-walked list"
parent: "Run 3 carry-overs (grounding_C). Round R8."
decisions: ["Addendum D26", "Addendum D23", "Addendum D27"]
owner-overlap: "All Run 4 rows (demo covers every new screen), CO-1 to CO-5"
screens: ["scr-pm-list", "scr-pm-form", "scr-pm-detail", "scr-pm-change-review", "scr-pm-suspend", "scr-pm-lookahead", "scr-pm-import", "scr-pm-compliance", "scr-pm-route-form", "scr-pm-meter-forecast", "scr-clk-template-list", "scr-clk-template-form", "scr-clk-wo-panel", "scr-ins-tracker-list", "scr-ins-tracker-detail", "scr-pln-board", "scr-pln-backlog", "scr-pln-schedule-dialog", "scr-pln-freeze", "scr-pln-availability", "scr-pln-readiness", "scr-pln-myday", "scr-pln-print", "scr-pln-calendar-exclusions", "scr-pln-site-timezone", "scr-aut-rule-list", "scr-aut-rule-form", "scr-aut-rule-test", "scr-aut-run-log", "scr-prj-list", "scr-prj-form", "scr-prj-detail"]
components: []
---

# CO-6 - Demo, docs, form-key re-base, seed, bundle budget

## Requirement

Closing work for Run 4 (round R8), recorded as one carry-over entry (Addendum D26). It has these parts.

1. Demo: narrated steps and cards for every new screen in the registry above. REUSE the pattern in Runs\Run1\demo: append to `STEPS` in narrated-walkthrough.mjs, add `{id, who, title}` and a card per first-seen route plus a result line in demo-mode.mjs, update README counts, run `node demo-mode-selftest.mjs --repo <repo>`. Current baseline 57 steps and 75 cards (grounded A section 8). Cards about 45 words or fewer. Card copy avoids the ban words in demo-mode-selftest.mjs:227 (including offline, PDF, push, later release, safe/safety, prevent, secur, compliance, certif, deferred, pack); write "routine maintenance" or "planned maintenance", never "preventive". The step list is walked as Planner, Supervisor and Technician. Demo length estimated from card pause times (8 s plus 70 ms per character), not step count. Projects steps and cards are added only if WOM-61 to 63 were built.
2. Docs updates: security notes, runbooks, licence register, library-currency list, data dictionary entries for every new table (S1 to S12 additions), and the repo copy of UI Standard section 11 (state tables and the `module.entity.transition` pattern). NET-NEW text; REUSE the existing docs folders. No new library licence expected (Addendum D27); the register records that.
3. Form-key re-base: the form-keys spec (frontend shell form-keys.spec.ts) has a hard count `MEASURED_FORMS = 189`; re-base it with a dated comment after the new screens' forms (each with a unique stable `data-ww-form` key, prefixes by feature) are added. The spec scans features only, so new Run 4 forms must carry unique keys (grounding_C).
4. Seed: the Run 4 seed and walk add a Supervisor user and an approval rule (the Run 3 seed lacked both; a PM generated order that needs approval and a planner, supervisor and technician walk require them). Existing seed data is not rewritten; additions are idempotent.
5. Bundle budget: the production initial bundle stays at or under 600 kB (last recorded 599.96 of 600 kB); all new routes are lazy-split and add no eager strings; the budget is not raised without a recorded fork for Scott.

Also closes: the carry-over statuses of CO-1 to CO-5 are checked, and test edits to existing tests are disclosed per round.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Orchestration lesson 18 [V grounding_C]: any Run 4 route must be lazy; the budget check is part of the build gate.
- Orchestration lesson 12 [V grounding_C]: the demo must run on a fresh seed with 0 reloads, 0 retries, 0 error banners, 0 refused GETs, then reset to the fresh seed.
- The words on screen must respect the viewer copy rules (no mention of offline, PDF, push or later release) [V grounding_A section 8].
- Whether the self-test needs new ban words for Run 4 is [U].

## Acceptance

### CO-6-AC1: Demo covers every new screen

- **Given** the Run 4 build
- **When** the demo self-test runs
- **Then** every built screen in the registry has a step and a card, step and card counts match the README, and zero checks fail

### CO-6-AC2: Card copy rules (negative)

- **Given** a card containing "offline", "PDF", "push", "later release" or "preventive"
- **When** the self-test runs
- **Then** it fails and names the card

### CO-6-AC3: Form-key spec re-based

- **Given** the new forms added in Run 4
- **When** the form-keys spec runs
- **Then** every form has a unique key, the measured count equals the real count, and a dated comment records the re-base

### CO-6-AC4: Seed has a Supervisor and an approval rule

- **Given** a fresh Run 4 seed
- **When** the walk signs in as Planner, Supervisor and Technician
- **Then** each signs in, a PM-generated order needing approval reaches the Supervisor, and the system actor never approves

### CO-6-AC5: Bundle budget kept

- **Given** the production build
- **When** the build gate checks the initial bundle
- **Then** it is at or under 600 kB, every new route is lazy, and no budget value in angular.json changed

### CO-6-AC6: Docs updated

- **Given** the delivery
- **When** the docs checklist is reviewed
- **Then** security notes, runbooks, licence register, library-currency list, data dictionary entries for every new table and the UI Standard section 11 repo copy are present and dated

## Out of scope here

Fixing deferred carry-overs (kept per the lean in grounding_C); real-device checks.

## Open questions

- Raise of the 600 kB budget if lazy-splitting is insufficient: Scott, only by a recorded fork.

## Test notes

demo: `node demo-mode-selftest.mjs --repo <repo>`. frontend: form-keys spec, bundle build gate. integration: seed walk as three roles.

## Resolution (Run 4)

- Evidence: Run 4 round R8 (backend, frontend, demo and docs; the R8 commit) on branch feature/20261104-wrenchwell-run4. AC1/AC2/AC4: the narrated demo (Runs\Run1\demo) gains 19 steps and 39 cards for every new Run 4 screen - 76 steps and 114 cards in total (Run 3: 57 / 75) - with a Supervisor (Sid) and an approval rule created through the API, the run folder as a parameter and output outside the repo; the self-test (168 checks) enforces the ban-word regex (prevent, safety, offline, PDF, push, later release, and more) on every card; headless dry run 76/76 on the final stack. AC3: form-key guard re-based (MEASURED_FORMS 189 -> 246). AC5: initial bundle 597.12 kB under the unchanged 600 kB budget. AC6: security pack (docs/security/run4-threat-model.md incl. projects), runbooks (worker catch-up, clock template change, automation kill switch), data dictionary regenerated per migration (M046-M056), licence register and library-currency (@angular/cdk drag-drop), UI Standard section 11 repo copy (11.5-11.8), decision register docs/requirements/run4-decision-register.md (K1-K156).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 note (Run 4)

- Status unchanged (Resolved). At the Gate 4 head 630d5b9, on a freshly reset wrenchwell_20261104_run4_dev_r8 (Saturday 2026-11-07), the headless dry run passed 75 of 76 steps (114 cards; 152 session touches, 0 automatic reloads, 2 re-navigating retries, 0 error banners, 0 refused GETs). The only failure is t5, the pre-use check on a phone: the site has no pre-use check due on a non-working day, and the walkthrough states the step can be shown on a working day only. Fixed after the run: on a non-working day the demo set-up (and the run4-r5 E2E set-up, a disclosed edit) now adds a one-day extra working day for today through the site calendar API, then generates the check. The product rule is unchanged. Re-run of t5 only: 1 of 1 passed on Saturday 2026-11-07. The narrated-walkthrough.mjs backup is kept as *.pre-g4. The G4-A4 change (an entered certificate is sealed by a second person) passed in the walkthrough. Initial bundle 597.12 kB (budget 600 kB, unchanged).
