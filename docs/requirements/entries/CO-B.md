---
id: CO-B
title: "Carry-over: wwRestore fires change on every radio (latent)"
module: "Platform (PLT) - Frontend shell"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "Built in R2a commit 0478726 (restore-form radio restore; restore-form-radio-change.spec.ts); confirmed in R7 grounding; resolved, not yet live-verified by the orchestrator"
source: "grounding_C lead (b) R1-5; Architecture Addendum Run 3 D20"
parent: "C-04 form restore (Run 2)"
decisions: ["D20", "D16"]
owner-overlap: "The shell owns restore-form.ts; S2 forms opt in per data-ww-form"
screens: ["scr-wom-closeout", "scr-wrq-public-form"]
components: []
---

# CO-B - wwRestore fires change on every radio (latent)

## Requirement

In `frontend/src/app/shell/restore-form.ts` (verified in the worktree), the setter at lines 91-98 sets a radio's `checked` (line 94) and then dispatches `input` and `change` events (lines 97-98) on every control it visits. For a radio group with `ngModel`, that fires the change handler on every radio of the group, including the ones that are not selected, so the last radio visited can win and the bound value ends wrong. No form uses a radio inside a restored form today, so it is latent. S2 closeout and intake forms are likely to have radio groups (closeout level, planned work yes/no, urgency). Fix: dispatch change only for a radio that ends up checked (and nothing for the others), keeping checkboxes and plain controls as they are. Fix before any radio form opts in to restore. Local change in restore-form.ts only; `shell/dirty.ts` is not touched (OF1 regression lesson). If no S2 radio form opts in, the fix is still cheap and kept.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a restored closeout form that silently selects the wrong option is worse than a lost draft, since the technician may not notice [INF].
- [V] Lines 88, 91-98 in the worktree; the stored value of a radio group is the selected value, or a boolean for a single radio.
- The behaviour with Angular `ngModel` versus reactive forms is [U] until the unit test shows it; the Developer writes the test first.

## Acceptance

### CO-B-AC1: Group restores the stored choice

- **Given** a form with a three-option radio group bound with ngModel, opted in to restore, with option 2 selected and the page reloaded
- **When** the draft is applied
- **Then** option 2 is checked and the bound model equals option 2

### CO-B-AC2: Only the selected radio fires change

- **Given** the same group with a change counter on each radio
- **When** the draft is applied
- **Then** change fires once for the selected radio and not for the others

### CO-B-AC3: Checkboxes and text unchanged

- **Given** the existing restore tests (qualification form with checkbox and text fields)
- **When** the suite runs
- **Then** all pass unmodified, and the dirty tracker still marks a restored form as dirty so Leave-this-page works

### CO-B-AC4: No cross-user restore (negative)

- **Given** a stored draft for user A
- **When** user B opens the same route
- **Then** nothing is restored

## Out of scope here

Opting forms in (each S2 entry decides), server-side drafts, changes to dirty.ts.

## Open questions

- None.

## Test notes

frontend unit tests for restore-form with a radio group (written first, red). e2e: closeout form reload on the phone project if it opts in (MOB-25-AC6).
