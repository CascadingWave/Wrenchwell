---
id: HCF-38
title: "Agency finding records with a closing precondition"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-38 (WOM-14, WOM-32, WOM-50); grounding G4 (HCF-38); Run 13b Addendum HR23"
tag: NET-NEW
decisions: ["HR23", "HR28", "D4", "D4a"]
owner-overlap: "HCF-37 (parent record), HCF-40 (packet agency_findings), HCF-42 (sealed after close), core WOM-14 follow-up, Retention/PackFollowUps"
screens: ["Agency inspection detail: findings list", "Finding detail and close dialog"]
components: ["Pack record type hcf_agency_finding", "close_preconditions layout key (beside SignPreconditions.cs)", "PackFollowUps (Retention/PackFollowUps.cs)", "IPackRecordLifecycle (PackRecordContracts.cs:122, runs after close)"]
---

# HCF-38 - Agency finding records with a closing precondition

## Requirement

**Agency findings.** Each deficiency or condition an agency lists on an inspection becomes a line with a work order link, a due date entered by the licensee and a status. A line closes only with the closing work order's closeout and a note. The product does not interpret the agency's letter.

Priority (F6): Should (Pack-1). Source (F6): REG [V] 482.41(b)(6); WOM-14, WOM-32, WOM-50.

## Grounding

Tag: NET-NEW shape on REUSE. The tracker holds one `FailFinding` and one follow-up order (`Run4Inspections.cs:112-115`), no lines. Pack records link to `work_order`, `inspection`, `pack_record` (`M113:29`); entries are append-only (`M113:76`) but entry fields cannot reference a work order (`PackManifestValidation.cs:20`), so one pack record per finding with a record-level link. The lifecycle hook `Retention.Contracts/PackRecordContracts.cs:122` (`ClosedAsync`) runs after the close and cannot refuse. Follow-up creation: `Retention/PackFollowUps.cs`. Sign preconditions pattern: `Retention/SignPreconditions.cs` (evaluated inside the signing transaction, refusal audited).

## Design

- DATA: regulated pack record type `hcf_agency_finding`: `agency_words` (verbatim, max 2000), `licensee_due_date`, `status` (open, closed), `agency_record` (link to the parent), `work_order` (record-level link), `closing_note`; layout `close_preconditions`: `[{kind: linked_order_closed_with_closeout, link: work_order}, {kind: note_present, field: closing_note, min: 10, max: 2000}]`.
- CODE (generic, no pack literal): evaluate `close_preconditions` before the status moves to the closing value, inside the close transaction; failure is a coded 422 `close_precondition_failed` with the failing item, one audit row `records.packrecord.close_refused`, nothing written. This gates the finding only; closing finished work orders is never blocked (D4a).
- Follow-up order is created idempotently per finding. No migration. After closing, addenda only (HCF-42).

## Acceptance

### HCF-38-AC1: A finding closes with the order's closeout and a note
- **Given** finding F-1 "Exit sign light out, third floor east" (agency's words) with licensee due date 2026-12-05, linked to WO-4412
- **When** WO-4412 is closed with its closeout on 2026-11-30 and Hannah Pruitt closes F-1 with the note "Lamp replaced, sign tested"
- **Then** F-1 closes, the record is sealed, and the packet shows F-1 with the order, due date and note

### HCF-38-AC2: Closing before the closeout is refused and audited
- **Given** F-1 open and WO-4412 still in progress
- **When** Hannah tries to close F-1 with a note
- **Then** 422 `close_precondition_failed` naming the linked order item, F-1 stays open, one `records.packrecord.close_refused` row

### HCF-38-AC3: A note is required
- **Given** WO-4412 closed with closeout
- **When** Hannah closes F-1 with an empty note, then a 9-character note
- **Then** both 422 `close_precondition_failed` naming `closing_note`; a 10-character note succeeds

### HCF-38-AC4: Non-person sources cannot close
- **Given** F-1 ready to close
- **When** a rule, an import row and an AI actor each try to close it
- **Then** each refused (`regulated_action_person_only`) with one row each

### HCF-38-AC5: Cross-org and replay
- **Given** Bravo's administrator and an unknown uuid; and a close sent with operation id OP-21 three times
- **When** they read or close Alpha's F-1
- **Then** 404 with one identical body; the replayed close gives one closed row and one audit row; NC1 Hannah 200, NC2 Bravo own finding 200

### HCF-38-AC6: Work order closing is not blocked by the finding
- **Given** WO-4412 whose finding F-1 is open
- **When** a technician closes WO-4412 with closeout
- **Then** the order closes normally (D4a); only F-1's own close is gated

## Deviations and open points

The close_preconditions evaluator is new generic code beside SignPreconditions; Developer may place it in the same class if the evaluation point is shared (decide at build).

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
