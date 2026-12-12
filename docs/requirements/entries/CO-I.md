---
id: CO-I
title: "Carry-over: documents.ts duplicate form key strings in one constant"
module: "Platform (PLT) - Frontend documents"
priority: Could
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "grounding_C lead (i) UX-keys; Architecture Addendum Run 3 D20; L-UX1-FORMSCAN"
parent: "C-03 test notes (Run 2)"
decisions: ["D20"]
owner-overlap: "The document UI (asset-records) owns documents.ts; Run 3 attachment UI may copy its pattern"
screens: []
components: []
---

# CO-I - documents.ts duplicate form key strings in one constant

## Requirement

In `frontend/src/app/features/asset-records/documents.ts` (verified in the worktree) the form key strings `document-add` and `document-revise` appear twice each: as `data-ww-form` in the templates (lines 87 and 120) and as the dirty-tracker keys in `dirty.clear(...)` (lines 213 and 214). Put each in one constant and bind the template with `[attr.data-ww-form]`, so a rename cannot leave the two out of step. Condition: fix if documents.ts is edited or its pattern is copied for request or work order attachments in Run 3 (grounding_C lead (i)); otherwise it stays carried. When the pattern is copied, the new attachment forms use the constant pattern from the start. The form-name structural test (scanning src/app) must still pass and sees the stable names. Local, no behaviour change. Not in scope: `dialogs-ok` (dialogs.ts:56) and `common-add` (common.ts:120), carried unless those files are edited.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Developer hygiene item, no SME lens applies; [V] the four occurrences at the cited lines.
- Per the Run 2 R2-13 ruling document-add and document-revise are not opted in to restore (file input as main field); this must not change [V Run 2 decision register].
- Whether `[attr.data-ww-form]` binding is picked up by the form-name scan test (static template scan) is [U]; if not, the scan test is adjusted and the change disclosed.

## Acceptance

### CO-I-AC1: One constant per key

- **Given** documents.ts after the change
- **When** the file is searched for the literal strings
- **Then** each of `document-add` and `document-revise` is defined once as a constant and used by the template and the `dirty.clear` calls

### CO-I-AC2: Behaviour unchanged

- **Given** the add and revise forms
- **When** a user edits, cancels, and leaves, or saves
- **Then** the Leave-this-page prompt and clearing behave exactly as before, and the existing e2e and unit tests pass unmodified

### CO-I-AC3: Form-name test still green

- **Given** the structural form-name scan over src/app
- **When** it runs
- **Then** it finds both names present and unique, with no duplicate-name finding

## Out of scope here

dialogs.ts and common.ts keys (carried), changing restore opt-in.

## Open questions

- Condition: do this only if documents.ts is edited or copied in Run 3; the Developer records which.

## Test notes

frontend: form-keys.spec and the existing documents tests. No new e2e.
