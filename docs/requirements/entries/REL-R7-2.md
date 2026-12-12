---
id: REL-R7-2
title: "Dead code and stray literal sweep (no check is deleted)"
module: "Release hardening (all modules)"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "scope.md 1C; item_list.md REL-R7-2; existing guards backend/tests/Wrenchwell.Tests.Structural/RuleGovernedLiteralTests.cs, NoDesignAidInAppTests.cs, NoEgressAndNoLicenceTests.cs, docs/library-currency.md"
parent: "Workstream C, round R4."
decisions: ["scope lean 2 and 4 (never close a finding by deleting the check; smallest change)"]
owner-overlap: "CO-R7-17 and CO-R7-18 (small items already named there), REL-R7-3"
screens: []
components: ["RuleGovernedLiteralTests (REUSE)", "a dead-code report (script output kept in the run notes)", "removals proven unreferenced"]
---

# REL-R7-2 - Dead code and stray literal sweep

## Requirement

Find and remove only what is provably unused, and move stray literals that belong in rule data or constants. Method (no new library; the compiler and the existing structural scanners): (1) compile the affected projects with analyzers for unused private members and unused usings as a REPORT first; (2) for each public symbol the report lists, prove no reference in `backend/src`, `backend/tests`, `frontend/src` (by name, reflection strings, route strings, seed JSON, SQL); (3) for stray literals, extend the existing literal scan (`RuleGovernedLiteralTests`) with the rule the sweep finds (for example numeric limits written in code that exist as rule data: `max_rows`, `limit.*`, retention days) and fix the hits by reading the rule; (4) frontend: unused components, routes without a menu or link target, strings never referenced; (5) remove commented-out blocks and stale TODO or FIXME notes that name a closed finding.

Hard rules: no check, guard, validation, audit write, permission or tenant filter is deleted or weakened; a removal is allowed only when a test or the compiler proves it is unreachable; each removal is its own small commit with the proof in the message; the demo and the E2E chains stay green; nothing in the migrations (M001 to M074 frozen) is edited.

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Priya Nair [SME]: a release candidate with dead routes is an attack surface and a maintenance cost [INF].
- Deleting a check to "clean up" is the failure mode the scope forbids [V scope lean 2].

## Acceptance

### REL-R7-2-AC1: Red test, the extended literal scan fails on a seeded stray literal
- **Given** the literal scan extended with the rule found by the sweep and a fixture file containing a hard-coded limit
- **When** the scan runs
- **Then** it flags the fixture (negative control) and reports zero hits on the product code after the fixes

### REL-R7-2-AC2: Every removal is proven unreferenced
- **Given** each removed symbol, route or string
- **When** the commit is reviewed
- **Then** the message names the proof (compiler warning, search set, or a test) and the full backend, frontend and E2E suites at the Gate 4 head show no new failure

### REL-R7-2-AC3: No check lost (negative)
- **Given** the diff of the sweep
- **When** a structural test compares counts of permission attributes (`Requires(`), audit writes (`WriteAsync(new AuditEntry`) and tenant guards by file before and after
- **Then** none decreased except by a named, justified removal of a whole dead endpoint (listed in the commit)

### REL-R7-2-AC4: Routes and menu stay consistent
- **Given** the frontend route table and the menu
- **When** the existing menu tests and the route structural test run
- **Then** every route is reachable from a menu item, a link or a redirect, or is on a short written allow-list, and no deep link in the docs breaks

### REL-R7-2-AC5: Report delivered
- **Given** the sweep
- **When** it ends
- **Then** a short list of what was removed, what was found but kept (with the reason) and what was moved to rule data is added to the Gate 5 package

## Permissions

None.

## Blast radius

Any file, kept small by one commit per removal. Risk Low-Medium.

## Screens

None.

## Out of scope here

Refactors, renaming, new abstractions, dependency upgrades, dead code inside frozen migrations.

## Open questions

- None.

## Test notes

structural (extended literal scan, check-count guard), then the full regression at Gate 4.

## Resolution (Run 7 Developer)

- Evidence: commit 225a2dd (harness, scale-up, baseline doc), with af16efb..0af6ee4 and d218a13 for the REL tests. Sweep in five commits with proofs: G1 af16efb (31 unused usings), G2 33de65d (3 unused private members), G3 612d283 (2 unused frontend imports), G4 639c439 (7 stray limits to named constants), G5 0af6ee4 (carried items 17a and the PM rule warn-once); carried items 9 and 10 in 1d78a15. Tests by QA qa18 in d218a13: the extended limit scan with its fixture, the per-file count baseline of Requires, Public, audit writes and tenant guards at 4232f8e (no drop), every route reachable with a written allow-list (4 routes added with reasons, disclosed). Found but kept: unused parameters listed in the run status (the SAML acsUrl lead checked by the Compliance/Security Engineer: the recipient and destination are validated before that call).
- Disposition: resolved; full regression at the Gate 4 head owed; the measured stack ran a Debug API (stated in the doc)
