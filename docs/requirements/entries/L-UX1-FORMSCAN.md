---
id: L-UX1-FORMSCAN
title: "Form-name check scans features only"
module: "Platform (PLT)"
priority: Should
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Gate5_Report_UX1 lead (form-name scan); Runs/Run2/work/leads.md section 2.5; Architecture Addendum v1 D13"
parent: "UX1 structural test shell/form-keys.spec.ts"
decisions: ["D13"]
owner-overlap: "UX1 usability standard"
screens: []
components: []
---

# L-UX1-FORMSCAN - Widen the form-name check

## Requirement

`shell/form-keys.spec.ts` looks only at `src/app/features`, so a tracked form added in `shell/` or elsewhere is not checked [V leads.md 2.5]. Decision D13: widen the scan to `src/app` (spec files excluded; forms marked `role="search"` or `data-ww-nodirty` skipped); mark any existing shell form that fails with `data-ww-nodirty`. The count guard (greater than 40) stays tied to the wider scan.

Listed, not built here (lean in leads.md): duplicate key strings in documents.ts (fix if C-03 touches it); `dialogs-ok` (harmless); `common-add` (latent). Also listed: D2 (audit and holds readable by a site-limited holder, lean fix next run) and F6.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: a structural test only protects what it scans [INF].
- Priya Nair [SME]: test-only change plus attributes; no runtime behaviour moves [V leads.md 2.5].

## Acceptance

### L-UX1-FORMSCAN-AC1: Scan covers src/app

- **Given** the form-keys test
- **When** it runs
- **Then** it reads forms under src/app (not only features) and passes with the existing forms, shell forms marked data-ww-nodirty where they are not tracked

### L-UX1-FORMSCAN-AC2: A new unnamed form anywhere fails (negative)

- **Given** a temporary tracked form without a data-ww-form name added under shell/
- **When** the test runs
- **Then** it fails naming the file

### L-UX1-FORMSCAN-AC3: Count guard still holds

- **Given** the widened scan
- **When** the test counts forms
- **Then** the count is at least the previous guard (40) and the guard is updated to the new count

## Out of scope here

Not in scope / deferred: the duplicate key strings in documents.ts, `dialogs-ok`, `common-add` (listed with a lean); D2, F6 (listed) [V leads.md]. shell/dirty.ts is not touched.

## Open questions

- None.

## Test notes

frontend unit: form-keys.spec.ts only.

## Closure (Run 2, Round A)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit 2ca7508 on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red before the change. Disposition: resolved, verified by automated tests and the Round A E2E on the Developer stack; lines marked live-auth-owed are not yet exercised live.

- AC1: frontend unit shell/form-keys.spec.ts scans src/app (spec files excluded); no shell form needed data-ww-nodirty (none exists outside features).
- AC2: UXFORMSCAN_AC1_GivenShellComponentWithUnkeyedTrackedForm_WhenChecked_ThenReportedByFileName (negative control).
- AC3: count guard re-based to the measured 109 forms.
