---
id: CO-R5-3
alias: "Run 5 CO-3 (file renamed: Run 4 already holds CO-3)"
title: "Run 5 close-out: narrated demo, docs, form-key re-base, seed and consistency checks"
module: "Parts, inventory and purchasing (INV) - Close-out and hardening"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Runs/Run5/work/grounding_C.md sections 2 (lessons 17, 21, 27-29) and 3 (kickoff paragraph 3 and 4); grounding_A.md sections 2.18, 4; Addendum Run 5 section 5 (R4), D26, D28"
parent: "Run 5 round R4 (last round: demo, docs, form-key re-base, seed update)."
decisions: ["Addendum D26", "Addendum D27", "Addendum D28", "Addendum D30", "RS4", "RS8"]
owner-overlap: "CO-2 (amended tests), CO-1 (seams), every Run 5 INV entry (demo and docs cover them), Run 4 demo (76 steps, 114 cards baseline)"
screens: []
components: ["narrated-walkthrough.mjs steps", "demo-mode.mjs cards", "seed (Storeroom user, vendors, parts)", "docs set", "form-keys MEASURED_FORMS", "Run 5 consistency checks"]
---

# CO-3 - Close-out: demo, docs, form-key re-base, seed, consistency

## Requirement

The last round ends with the narrated demo updated, the documents current, the form-key list re-based, the demo seed extended and the cross-artifact consistency checks run, so the Gate 5 package describes what exists. Source: kickoff structure "Last round always: demo, docs, form-key re-base, seed update, report new demo step count (Run 4 ended 76 steps / 114 cards)".

No product screen is added here. REUSE (confirmed paths): the demo set in the product folder `Runs\Run1\demo` (outside the repo): `narrated-walkthrough.mjs` (steps array, each `{ id, who, title, screen, route, ... }`), `demo-mode.mjs` (cards and pacing), `demo-mode-selftest.mjs` (copy rules), `start-demo.ps1` (run folder is a parameter), `README.md` ("New in this version" tables); frontend e2e mirror `frontend/e2e/run4-r1..r8` pattern; `docs/` files named below; form key list in the frontend form-key test (Run 4 re-based 189 to 246). NET-NEW: the Storeroom persona, receiving and count steps, Run 5 docs.

### Narrated demo (steps and cards)

- Add a **Storeroom persona** (person name chosen by the Developer, role Storeroom) alongside Avery (Administrator), Sid (Supervisor and approver), Pat (Planner), Toni (Technician, phone 320 px) and the reviewer. There is no storeroom step today.
- Steps to add, each with a card (Run 4 baseline 76 steps and 114 cards; the final count is reported): Storeroom creates a part and a bin with a label print view; Storeroom receives stock against a PO on the phone wizard (partial receipt, then final); an over-receipt is held and Sid approves it; Toni issues a part by typed number and by scan on the work order parts panel and returns an unused one; a short issue shows a backorder flag; Pat sees parts readiness on the planning board; the reorder suggestion creates one draft requisition; Sid approves and the requester cannot self-approve (shown as a refusal); PO print view and recorded send (no email, no PDF); a count: Storeroom counts blind on the phone, Sid approves the variance, the count posts; a calibration record with an out-of-tolerance follow-up order; stock CSV import dry run then commit; a project parts roll-up; an out-of-site 404 shown to a Site A user.
- Card copy rules (viewer cards and narration): avoid the words offline, PDF, push, later release, and by regex prevent and safety; `demo-mode-selftest.mjs` extended with the new cards. The cards say "print view" and "recorded send", never "PDF" or "email sent".
- Existing accessible names of existing screens stay (demo selectors depend on titles and main buttons); the new Parts group items do not rename anything.
- Set-up goes through the product API with a signed-in session, never SQL; run folder is a parameter; a database reset needs fresh demo state (lesson 12); the final-head dry run on a FRESH seed has 0 automatic reloads, 0 retries, 0 error banners and 0 refused GETs, then the stack is reset to a fresh seed.
- Card time is 8 s plus 70 ms per character; report the measured demo length.

### Docs

- `docs/security`: a new `run5-threat-model.md` (stock quantity integrity and concurrency: double issue, negative stock, race on reserve; cost and price disclosure; PO approval and duty separation; vendor contact data; receiving tolerance; tenant isolation of every new table; CSV formula injection; reorder notices and the one-draft rule; retention of ledger, POs, receipts, counts, calibration; idempotent Worker; secrets), plus the README index and updates to retention-and-legal-hold and run3-exports patterns where touched.
- `docs/runbooks`: stock reconciliation (ledger versus balance consistency check and nightly job), stuck in-transit transfers, held receipts, reorder job and its lock, count posting, import undo.
- `docs/licence-register.md` UNCHANGED (no new library; D27) and `docs/library-currency.md` re-checked, with a one-line statement that no package was added.
- `docs/data-dictionary` regenerated for the new tables from the model (the README totals are stale: re-derive from disk), `docs/audit/event-catalog.md` extended with every `inventory.*` and `purchasing.*` event and the `workorders.partline.*` additions, with the head sha updated.
- UI Standard section 11 copy: the Parts menu group, screen names, UI words (Part, Storeroom, Bin, On hand, Reserved, Available, On order, In transit, Issue, Return, Scrap, Adjust, Transfer, Requisition, Purchase order, Receipt, Backorder, Count, Variance, Calibration; never the word inventory as a menu label).
- Traceability: `docs/traceability/requirements.md` and the Run 5 trace matrix list every entry; entries are marked Resolved in front matter by the Developer, not Closed.
- Decision register: `docs/requirements/run5-decision-register.md` with the next free K number after K185.

### Form-key re-base and seed

- The form-key structural test (`MEASURED_FORMS`) is re-based: every new `data-ww-form` name is listed, stable, held in one constant, and Cancel clears its key; the old total is replaced by the Run 5 total with the delta disclosed.
- Seed: a **Storeroom user** (baseline Storeroom role, inventory all except administer and override, purchasing view, create, edit, receive), a Supervisor with purchasing.approve and inventory.count and override, a user at another site (so out-of-site 404 can be walked), 3 vendors (one with an expired certificate), about 25 parts across categories with units and one case-of-12 conversion, 2 storerooms with bins, opening stock through an import batch (opening transactions, never a direct balance), one open PO, one requisition, one instrument. All passwords from the existing secrets directory, none in the repo.

### Consistency checks

- One shared registry (ids, verbs, audit names, screens) is checked by a registry test; a consistency helper runs after parallel authoring (Run 3 fixed 23 mismatches): permission verbs in all four places, audit names three segments, numbering kinds with sequences for existing orgs, state tables equal their SQL CHECKs, every screen id has a mockup file, every table is in the catalog and has an isolation class with a negative control.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. All storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: the demo must show where a quantity came from for every number on screen; the ledger history is part of the story [INF].
- Rosalie Thibodeaux [SME]: the phone steps (receive, issue, count) are shown at 320 px on the technician and storeroom devices [INF].
- Viewer copy avoids compliance claims; calibration and substitution are record-keeping aids [V registry].
- Whether the demo length is acceptable for a reviewer is [U]; measure and report it.
- Roles, audit, retention, export: RS where docs describe them.

## Acceptance

### CO-3-AC1: Storeroom persona and steps exist

- **Given** the updated demo set and a fresh seed
- **When** the dry run executes
- **Then** a Storeroom persona signs in, the steps listed above run, each has a card, the final step and card counts are reported against the Run 4 baseline of 76 and 114, and the measured length is recorded

### CO-3-AC2: Copy rules hold (negative)

- **Given** all new viewer cards and narration
- **When** the self-test runs
- **Then** it finds none of offline, PDF, push, later release, and no match of prevent or safety by regex, and the cards describe the PO as "print view and recorded send"

### CO-3-AC3: Clean dry run on a fresh seed

- **Given** a reset database and cleared demo state
- **When** the final-head dry run completes
- **Then** it shows 0 automatic reloads, 0 retries, 0 error banners and 0 refused GETs (expected 404s listed separately), and the stack is reset afterwards

### CO-3-AC4: Seed through the product

- **Given** the demo seed script
- **When** it runs against a fresh stack
- **Then** the Storeroom user, Supervisor, other-site user, vendors, parts, storerooms, bins, opening stock, a PO, a requisition and an instrument exist, created through the product API (opening stock through an import batch, so the ledger explains each quantity), and no secret is stored in the repo

### CO-3-AC5: Docs current

- **Given** the docs list above
- **When** the doc check runs
- **Then** the Run 5 threat model, runbooks, data dictionary, event catalog and UI Standard copy exist and name every new table, event and screen, the licence register is unchanged with the no-new-library statement, and library-currency is re-checked

### CO-3-AC6: Form-key re-base

- **Given** the new forms
- **When** the form-key test runs
- **Then** every `data-ww-form` name is listed once, Cancel clears its key, and the changed total and delta are disclosed in the status file

### CO-3-AC7: Consistency checks pass

- **Given** the registry and the consistency helper
- **When** they run on the final head
- **Then** zero mismatches in verbs, audit names, numbering kinds, state tables versus CHECKs, mockup files, catalog entries and isolation classes remain, and any exception is listed

### CO-3-AC8: Walk by role at 320 px

- **Given** the headless walk with Administrator, Planner, Technician, Auditor, Storeroom and Supervisor and a user at another site
- **When** the walk runs including the receive, issue and count screens at 320 px
- **Then** failed requests per page are counted, expected 404s are separated from defects, out-of-site 404 is walked, data created by the walk is listed, and not-walked items (real phone camera, Code128 decode, vendor email, PDF) are listed

## Out of scope here

New product features; Run 8 offline; accessibility work (rescinded 2026-11-04); a new licence or library; the Gate 5 report itself.

## Open questions

- The storeroom persona's display name and the demo length target (reviewer to confirm after measuring).

## Test notes

demo self-test and dry run (headless only; no narrated run during tests); structural: form-key and registry tests, licence register unchanged (NoEgressAndNoLicenceTests); docs check script; e2e specs `run5-r*.spec.ts` with phone tags for receive, issue and count. Report in the status file: step and card counts, dry run result, disclosed existing-test edits.

## Closure

Resolved in Run 5 R4: narrated demo (Runs\Run1\demo) with a Storeroom persona (Robin Storeroom) and Morgan Supervisor; 93 steps and 143 cards (Run 4: 76 and 114; +17 steps, +29 cards), estimated length about 108 minutes; self-test 186/186; dry run on a fresh seed 93/93 with 0 automatic reloads, 0 retries, 0 error banners and 0 refused GETs. Docs: run5 threat model, six runbooks, data dictionary regenerated (237 tables), event catalog Run 5 section, UI Standard 11.9, traceability rows, licence register and library currency (no package added). Form-key re-base 246 -> 305 (K246). Seed through product services (K240). Consistency: registry structural tests green, balance equals ledger sum on the dev and demo databases.

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
