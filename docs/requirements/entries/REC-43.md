---
id: REC-43
title: "Validation support package"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-43; grounding G3 (REC-43); Addendum PD18; RD6"
tag: PARTIAL
decisions: ["PD18", "RD6", "R4 of G3", "R6 of G3"]
owner-overlap: "REC-45 (release record names the pack ids that trigger the gate), REC-46 (the package is a restricted controlled document), REC-12 (R1, demonstration script), REC-44 (self-check evidence)"
screens: ["none (tooling and release process); statement shown as a pack notice"]
components: ["tools/validation-package/build.mjs (node built-ins only)", "scripts/ops/release-gate.sh and release-gate.ps1 (new step 6)", "scripts/ops/tests/release-gate.test.sh", "pack notices item validation_statement", "docs/release/known-issues.md"]
---

# REC-43 - Validation support package

## Requirement

**Validation support package.** Each release comes with: the list of requirements in the release traced to test cases; test evidence (results, dates, environment, version); known issues; release notes; installation instructions; and a scripted demonstration of the controls that detect altered records (REC-12). The licensee uses it in its own validation. The package says plainly that validation is the customer's responsibility and the package is not a validation. Acceptance (F3): for a sample of 10 pack requirements a reviewer can follow the trace from requirement to test case to result to version; a release without a package cannot be marked as a pack release. Priority: Must (Pack-1). Source: 21 CFR 11.10(a); PLT-07; PLT-40. Open question: Q9; scope and price are the Orchestrator's (RD6).

## Grounding

Tag: PARTIAL, mostly tooling and documents. Source: G3 REC-43, re-verified on main 6bc2978c.

- Pieces exist: 723 requirement entries with acceptance scenarios, the workbook generator mapping scenarios to tests (`tools/traceability/requirements-workbook.mjs:1-9`, node built-ins only), CI steps writing TRX files (`scripts/ci/steps.txt`), per-run release documents under `docs/release/`, the release gate (`scripts/ops/release-gate.sh:1-15`, bash with a `.ps1` twin and a harness `scripts/ops/tests/release-gate.test.sh`), `docs/install/README.md`.
- Not found: a generator joining requirement to test to result to version; stored test results per release; a known-issues file; the sentence "validation is the customer's responsibility"; a gate step requiring a package.

## Design

- `tools/validation-package/build.mjs` (no new library) reads the release record, the entries of the ids in its change list, the workbook, the TRX files of the candidate's CI run and `docs/release/known-issues.md`, and writes `validation-package-<version>/`: `requirements_trace.csv` (requirement, scenario, test name, result, run id, build version, `evidence` traced or no evidence), `test_evidence.csv`, `known_issues.md`, `release_notes.md`, `install.md`, `demonstration.md` (scripted detect-altered-record steps), `validation_statement.md` (plain statement plus the AI limits sentence: AI features are off by default and enabling one needs the customer's own validation of that feature) and `SHA256SUMS`. A requirement with no test yields a `no evidence` row, never an omission. The folder holds no tenant data.
- Release gate step 6 (both scripts): when the release record's change list names a `REC-` or `FDA-` id, a verifying `SHA256SUMS` and a `requirements_trace.csv` for the release version are required, else exit 1 "Validation package missing or not for this release" (fail closed).
- The statement also ships as the pack `notices` item. The wording never says the product validates, certifies or is compliant.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Security lens (Priya Nair persona) and records lens (Walter Fontaine persona): a pharma buyer will not start without this, so it is a Must [SME]. Data governance lens (Imani Broussard persona): the package must state the AI limits [SME]. Cost and scope are not argued here.

## Acceptance

### REC-43-AC1: a reviewer follows ten requirements from requirement to version
- **Given** a fixture release 0.2.0 whose change list names ten REC entries, their tests and a TRX file with results
- **When** `build.mjs` runs
- **Then** `requirements_trace.csv` has a row per scenario with test name, result, run id and build version "0.2.0", `SHA256SUMS` verifies, and the folder contains known issues, release notes, install, demonstration and statement files

### REC-43-AC2: a requirement with no test is shown, not hidden (negative control)
- **Given** one fixture requirement with no matching test
- **When** the tool runs
- **Then** its row says `no evidence`, the exit code is 0 with a warning count, and removing a test from a traced requirement turns that row to `no evidence`

### REC-43-AC3: the release gate refuses a pack release without a package
- **Given** a candidate whose change list names REC-31, with and without a valid package folder, and one with a package for another version
- **When** the gate harness runs
- **Then** the missing and wrong-version cases exit 1 with the named message, the valid one passes, and a candidate naming no REC or FDA id is unaffected

### REC-43-AC4: the package contains no customer data and the statement is plain
- **Given** a scratch build in a workspace that contains synthetic organizations Alpha and Bravo
- **When** the output is scanned
- **Then** no organization name, user name or tenant id appears, the statement says validation is the customer's responsibility and the package is not a validation, and the wording scan finds none of "compliant", "certified", "audit ready"

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC43_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
