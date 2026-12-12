---
id: REC-17
title: "Stricter option: all components at every signing"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-17; grounding G2 (REC-17); Addendum PD8"
tag: REUSE
decisions: ["PD8", "D8", "D35"]
owner-overlap: "REC-16 (relaxed mode), REC-15 (components)"
screens: ["pack settings (step-up)"]
components: ["StepUpSettingService", "pack settings read model (mode in force)"]
---

# REC-17 - Stricter option

## Requirement

**Stricter option.** A customer can require all components at every signing. Under PD8 this is the DEFAULT state (strict); the relaxed mode is the per-record-type opt-in. The setting is audited. Acceptance: with no relaxed setting, the second signing in the same session asks for the full ceremony. Priority: Should (Pack-1). Source: 11.200(a)(1) (a floor, not a ceiling); SME records lens.

## Grounding

Tag: REUSE. `StepUpSettingService` (`Modules.Retention/RecordSigning.cs:909-1052`): drafts, approval by a different administrator (`:970`), withdrawal, audited `records.stepupsetting.*` (`Retention.Contracts/SigningContracts.cs:19-21`), no row = strict (`:917-920`). Scope per record type only (F3's "role or organization" is not built; conservative).

## Design

- No new code for the rule. The pack settings read (`GET /pack-settings/regulated_records`) gains, per regulated record type, the mode in force today and its effective date (a read of `ModeAsync`); the screen text says every signing asks for both components unless a type is set otherwise.
- Scope stays per record type (ruling noted in `rc_R2.md`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): safety-critical types should stay strict [SME]. Field lens (Rosalie Thibodeaux persona): a clear "strict" label tells a technician why the code is asked again [SME].

## Acceptance

### REC-17-AC1: no setting means every signing asks both
- **Given** a regulated type with no step-up row, Dana Ortiz in one session
- **When** she signs record A and then record B ten minutes later
- **Then** both signings ask password and code, the settings read shows "strict" for the type, and no `records.stepupsetting.*` row exists

### REC-17-AC2: a withdrawn or future relaxed row is not in force (negative)
- **Given** an approved relaxed row effective next week, and a second type whose relaxed row was withdrawn before its date
- **When** Dana signs twice in one session on each type today
- **Then** both types ask both components, the read shows strict with the future date noted for the first, and a work order signature stays strict whatever the type row says (D35)

### REC-17-AC3: tenant isolation with a control
- **Given** Alpha's relaxed type in force and Nadia Cole of organization Bravo
- **When** Nadia reads the settings and asks for Alpha's type id
- **Then** Bravo's list shows only Bravo types (strict) and the Alpha id answers 404; control: Alpha's administrator reads 200 with the relaxed mode

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC17_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
