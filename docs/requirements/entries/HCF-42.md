---
id: HCF-42
title: "Regulated pack records take addenda only"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-42 (WOM-30, WOM-31, PLT-22; PD20); grounding G4 (HCF-42); Run 13b Addendum HR22, HR23, HR28"
tag: REUSE
decisions: ["HR22", "HR23", "HR28", "WOM-30"]
owner-overlap: "HCF-34, 35, 37, 38 (types), R2 impairment, fire watch and test types, Run 12 S27 refusal pattern"
screens: ["Record detail: Add addendum (existing)", "Sealed record banner (existing)"]
components: ["PackRecordService seal and addenda (Retention/PackRecordService.cs:21-23,424,523-576)", "RegulatedActorGuard (SharedKernel/RegulatedActorGuard.cs:10-26)", "approved revision freeze (Assets/Documents.cs:306)"]
---

# HCF-42 - Regulated pack records take addenda only

## Requirement

**Regulated pack records take addenda only.** Closed impairment records, closed life-safety test records, fire watch log entries, agency inspection records and plan revisions are regulated records: no reopen, no edit, corrections by dated addendum with a reason. A wrong asset or location is corrected by an addendum that keeps the original visible.

Priority (F6): Must (Pack-1). Source (F6): WOM-30, WOM-31; PD20.

## Grounding

Tag: REUSE. Closed regulated pack records are sealed, addenda only, no reopen (`Retention/PackRecordService.cs:21-23,424,523-576`); addendum kinds field_change, note, calc_recompute (`M089:122-138`); the person-only guard refuses sources import_batch, rule, sync, ai, system with one refusal row (`SharedKernel/RegulatedActorGuard.cs:10-26`, event `records.regulatedaction.refused`); approved revisions are frozen (`Assets/Documents.cs:306`); closed work orders are sealed (WOM-30). Gaps: the tracker instance has no guard (HCF-37); a plan correction is a new revision, not an addendum row.

## Design

- DATA: `regulated: true` on `hcf_agency_inspection`, `hcf_agency_finding`, `hcf_plan_checklist`, the plan header, and the R1 to R3 record types (impairment, test, fire watch log).
- CODE: none beyond HCF-37 (guard on the pack-linked tracker instance). No migration.
- Tests: each of rule, import, API key, sync and AI refused with one refusal row on each R4 type and on plan approval (Run 12 S27 pattern); reopen refused 409; edit of a sealed value refused; a wrong asset or location corrected by addendum with the original visible.

## Acceptance

### HCF-42-AC1: Sealed record refuses edit and reopen
- **Given** a closed `hcf_agency_finding` F-1 (status closed)
- **When** Hannah Pruitt edits the due date, and then sets status back to open
- **Then** both refused (422 sealed and 409 regulated reopen), the record is unchanged and the refusals are audited

### HCF-42-AC2: A correction is a dated addendum that keeps the original
- **Given** F-1 closed with a wrong work order link
- **When** Hannah adds an addendum kind `field_change` reason "Linked wrong order" with the right order
- **Then** the original link stays visible beside the addendum with date, actor and reason; the record's sealed value is not overwritten

### HCF-42-AC3: Non-person sources are refused on every R4 type
- **Given** one sealed or draft record each of agency inspection, finding, plan checklist and a plan revision
- **When** a rule, an import row, an API key, sync and an AI actor each try to sign, close, add an addendum or approve
- **Then** every attempt is refused with `regulated_action_person_only` and exactly one `records.regulatedaction.refused` row each; no record changes

### HCF-42-AC4: Plan correction is a new revision
- **Given** approved revision 3
- **When** a user tries to edit revision 3
- **Then** refused (frozen); a new revision 4 is the correction path and revision 3 stays readable

### HCF-42-AC5: Cross-org control and replay
- **Given** Bravo's administrator and an unknown uuid; and an addendum sent three times with operation id OP-42
- **When** they add an addendum to Alpha's record; Hannah repeats hers
- **Then** 404 with one identical body; one addendum and one audit row for the replay; NC1 Hannah 201; NC2 Bravo's own record 201

## Deviations and open points

None beyond the spec section 13.

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
