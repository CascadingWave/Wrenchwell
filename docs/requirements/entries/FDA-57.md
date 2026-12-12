---
id: FDA-57
title: "Pack-off behavior"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-57; grounding G5 (FDA-57); Addendum PD29, PD27, PD32, PD1; spec R8 3.7, 4.9"
tag: REUSE
decisions: ["PD29","PD27","PD32","PD1","HR16","D10","PLT-12"]
owner-overlap: "FDA-39 and FDA-40 (R7 types), FDA-36 (R7 review template and clock), FDA-53 (imported rows do not block), FDA-51 (records stay readable)"
screens: ["admin/packs/food (switch)", "admin/packs"]
components: ["blocks_switch_off on Food regulated types","regulated review clock template","OpenReviewTaskPackBlocker","PackBlockKinds.OpenReviewTask","ClockPackBlocker and OpenRegulatedRecordPackBlocker (as built)"]
---

# FDA-57 - Pack-off behavior

## Requirement

The Food pack cannot be switched off for a site while open corrective actions, open review tasks or running pack clocks exist there, until each is closed (the F2 text also says reassigned; PD29 reads this as closed or cancelled with a reason); the change is logged with who and why. Retained records stay readable. Acceptance (F2): attempt to switch off with one open corrective action is refused with the list. Priority: Must (Pack-1). Source: PLT-12; D10.

## Grounding

- Blockers registered at `Hosting/R7Registration.cs:49-53` (re-read); `OpenRegulatedRecordPackBlocker` reads content `blocks_switch_off: true` over every content version (`Retention/R7PackRecordHooks.cs:50-96`, re-read); `ClockPackBlocker` counts only clocks of templates with `regulated` (`Work/PackSwitchBlockers.cs:43-64`, re-read).
- A review task has state open, done or cancelled and its template carries `pack_code` (`M086*.sql`, re-read); a review task with no clock would not block.
- A switch change needs a reason of 1 to 500 characters and writes who and why; a blocked attempt writes `config.pack_switch.blocked` in its own unit (`Config/PackSwitchService.cs:85-87,249-250`, re-read). `PackBlockKinds.All` is a code array (`ConfigR7Contracts.cs:31-41`, re-read).

## Design

- Mark `blocks_switch_off: true` on `fda_corrective_action`, `fda_correction`, `fda_record_review` and any open-status regulated Food draft (the conformance test enumerates them); the Food 7-working-day and calibration review clock templates are `regulated: true`.
- New blocker `OpenReviewTaskPackBlocker` (module Work, registered beside `ClockPackBlocker`): open `app.review_task` rows whose template `pack_code` is the pack, site filtered; new kind `PackBlockKinds.OpenReviewTask` appended to `All`.
- Reassign is not offered (PD29): close, or cancel with a reason (ruling for Scott). After switch-off records stay readable and exportable; creation answers 404 (HR16).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): a pack-off that strands a half-open corrective action is worse than a refusal; show the list so the plant can finish each item [SME]. Records lens (Walter Fontaine persona): the reason and the person go on the audit row [SME].

## Acceptance

### FDA-57-AC1: switch-off with one open corrective action is refused with the list
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, one open corrective action CA-12 at Plant 1, and Elena Ruiz
- **When** Elena switches the Food pack off at Plant 1 with the reason "Closing line 2"
- **Then** the response is 409 listing CA-12 (kind open_regulated_record, label, site, since), `config.pack_switch.blocked` is written in its own unit with the counts and the reason, and the pack stays on

### FDA-57-AC2: open review task and running clock also block; closing allows the switch
- **Given** an open review task of a Food template with no clock, a running Food clock, and CA-12 closed
- **When** Elena tries again, then cancels the review task with a reason and lets the clock be closed, then tries a third time
- **Then** the second attempt is 409 listing the review task (new kind) and the clock; after both are closed or cancelled the third succeeds, with Elena's id, the reason and the pinned content version on one audit row

### FDA-57-AC3: retained records stay readable after switch-off (negative on creation)
- **Given** the pack switched off at Plant 1 and the records of the pack
- **When** Aisha reads and exports a closed corrective action, then tries to create a new Food record
- **Then** the read and the export work; the create answers 404; imported and outside-record rows never blocked the switch

### FDA-57-AC4: concurrency: two simultaneous switch-off requests
- **Given** one open corrective action and two requests sent at the same instant, then the item closed and one request repeated
- **When** all requests run
- **Then** both simultaneous requests are 409 with the list and one blocked-audit row each; after the item closes one request succeeds and a repeat answers "already off" as built, with exactly one pack-off audit row

### FDA-57-AC5: site scope and tenant isolation with a control
- **Given** an open corrective action at Plant 2 only, and Nadia Cole (Administrator of organization Bravo) with her own open items
- **When** Elena switches the pack off at Plant 1, and Nadia tries to switch Alpha's pack off by id
- **Then** Plant 1 switches off (the Plant 2 item does not block it); Nadia's call is 404 with the same body as unknown and Alpha's pack is unchanged; control: Elena's switch of Plant 2 is 409 with the item

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA57_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
