---
id: L-UX1-CANCEL
title: "Cancel on two forms leaves a false 'Leave this page?' prompt"
module: "Platform (PLT)"
priority: Should
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Gate5_Report_UX1 lead (Cancel); Runs/Run2/work/leads.md section 2.3; Architecture Addendum v1 D13"
parent: "UX1 per-form unsaved tracking (DirtyTracker, data-ww-form keys)"
decisions: ["D13"]
owner-overlap: "UX1 usability standard; C-04 shares the same files"
screens: ["scr-idn-user-detail", "scr-plt-tenant-detail"]
components: []
---

# L-UX1-CANCEL - False leave-page prompt after Cancel

## Requirement

Cancel closes the form but does not clear its unsaved key, so leaving the page asks "Leave this page?" although nothing can be lost [V leads.md 2.3]. Affected forms: `qualification-form` (features/identity/user-sections.ts, closeForm) and `tenants-save-limit` (features/operator/tenants.ts). Decision D13: clear the key on cancel in each component. NO app-wide listener or observer (that regressed other forms in UX1; shell/dirty.ts is not touched). documents.ts already does it right.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a warning that appears for no reason teaches people to click through real warnings [INF].
- Priya Nair [SME]: a clean fix is local; a global watcher is a regression risk [V UX1 lesson, leads.md section 0].

## Acceptance

### L-UX1-CANCEL-AC1: Qualification form Cancel clears the prompt

- **Given** a user who typed in the qualification form
- **When** they press Cancel and then navigate to another page
- **Then** no "Leave this page?" prompt appears

### L-UX1-CANCEL-AC2: Operator limit form Cancel clears the prompt

- **Given** an operator who typed in the tenant limit form
- **When** they cancel and navigate away
- **Then** no prompt appears

### L-UX1-CANCEL-AC3: Real unsaved work still prompts

- **Given** a user who typed in either form and did not cancel
- **When** they navigate away
- **Then** the prompt still appears

### L-UX1-CANCEL-AC4: Works together with C-04

- **Given** C-04 stored values for the qualification form
- **When** the user cancels
- **Then** both the dirty key and the stored values are cleared

## Out of scope here

Not in scope / deferred: a shared directive or observer; changes to shell/dirty.ts [V leads.md 2.3].

## Open questions

- None.

## Test notes

frontend unit: extend features/identity/qual-redraw.spec.ts; operator tenants spec. Same file pass as C-03 and C-04.

## Closure (Run 2, Round A; AC4 in Round B)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit 2ca7508 on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red before the change. Disposition: resolved, verified by automated tests and the Round A E2E on the Developer stack; lines marked live-auth-owed are not yet exercised live.

- AC1: frontend unit qual-redraw.spec.ts UXCANCEL_AC1_GivenTypedQualificationForm_WhenCancelPressed_ThenTrackerForgetsQualificationForm; E2E run2-roundA.spec.ts "UXCANCEL_AC1".
- AC2: tenants-cancel.spec.ts UXCANCEL_AC2_GivenTypedTenantLimitForm_WhenCancelPressed_ThenTrackerForgetsTenantsSaveLimit.
- AC3: UXCANCEL_AC1_GivenTypedQualificationForm_WhenNotCancelled_ThenTrackerKeepsQualificationForm and UXCANCEL_AC2_GivenTypedTenantLimitForm_WhenNotCancelled_ThenTrackerKeepsTenantsSaveLimit; E2E second half (the dialog appears without Cancel).
- AC4: owed in Round B with C-04 (the draft store does not exist yet); closeForm already clears the dirty key.

Open part: AC4 is owed in Round B (C-04).

Round B (commit 609914f): AC4 closed by qual-draft.spec.ts C04_AC4_GivenStoredDraft_WhenCancelPressed_ThenQualificationDraftDroppedAndOtherKept (Cancel clears the dirty key and drops the C-04 draft). The "Open part" above is done; entry Resolved.
