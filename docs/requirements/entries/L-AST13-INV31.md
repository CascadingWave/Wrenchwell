---
id: L-AST13-INV31
title: "Ruling: AST-13 and INV-31 move to 1.1 with the HVAC pack; nothing is built"
module: "Assets and Locations (AST) and Parts, Inventory and Purchasing (INV)"
priority: Should
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "cmms-phase-assignment.md (SC1, SC2 paragraphs); Runs/Run2/work/leads.md section 3; Architecture Addendum v1 D13"
parent: "AST-13 (Refrigerant appliance record, pack) and INV-31 (Refrigerant cylinders are stock, HVAC pack); both Should, tagged Pack"
decisions: ["D13", "SC1", "SC2"]
owner-overlap: "Phase file is owned by Owner; Run 9 handles the requirement-text amendments (AM-03, AM-18, AM-19, AM-25)"
screens: []
components: []
---

# L-AST13-INV31 - Ruling record (no build)

## Requirement

The phase assignment says rows tagged Pack that serve moved packs "(AST-13, AST-14, INV-31) were not changed and need a ruling"; after SC2 only AST-13 and INV-31 still serve HVAC and need a ruling [V leads.md section 3]. No ruling exists in the Run 1 files. RULING (agents, D13): both rows move to 1.1 (Pack) with the HVAC pack, because they depend on pack-only machinery that is not built (effective-dated full charge, appliance-linked transactions with reversal; CG-13, CG-14). The 1.0 count becomes 422. Reversible: it is a Phase cell edit only. NOTHING IS BUILT in Run 2. Because the phase file is Owner's, the ruling is listed in the Gate 5 package as "ruled by agents, confirm"; the requirement text is not edited beyond the Phase cell, and no other row is touched.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Colette Landry (HVAC) [SME]: refrigerant appliance and cylinder records belong with the HVAC pack, and building them without it would give a half-feature [INF].
- Walter Fontaine [SME]: no regulatory claim is made by moving the rows; refrigerant rules are not restated here [INF].

## Acceptance

### L-AST13-INV31-AC1: Ruling recorded and listed for Owner

- **Given** the Gate 5 package of Run 2
- **When** it is written
- **Then** it lists the ruling (both rows to 1.1, count 422, reversible) as "ruled, confirm" for Owner, and the decision register has one line with time, who, option, reason and reversibility

### L-AST13-INV31-AC2: Nothing is built

- **Given** the diff of Run 2
- **When** it is searched for refrigerant appliance, cylinder or charge code, tables or screens
- **Then** none exists

### L-AST13-INV31-AC3: Only the Phase cells change, and only after Owner confirms

- **Given** Owner confirms the ruling
- **When** the phase file is edited
- **Then** only the Phase cells of AST-13 (row 54) and INV-31 (row 102) change to the 1.1 value and no requirement text changes

## Out of scope here

Not in scope / deferred: any build; wording fixes of the old REF numbers (Run 9 amendments); AST-14 (stays in 1.0).

## Open questions

- Owner: confirm the ruling and the phase file edit.

## Test notes

None (record only).

## Closure (Run 2, Round A)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit 2ca7508 on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red before the change. Disposition: resolved, verified by automated tests and the Round A E2E on the Developer stack; lines marked live-auth-owed are not yet exercised live.

- AC1: decision register line R2-08; listed for the Gate 5 package as "ruled by agents, confirm" (Owner).
- AC2: nothing built: no refrigerant appliance, cylinder or charge code, table or screen in the Run 2 diff (re-checked at Gate 4).
- AC3: waits for Owner; the agents do not edit the phase file.
