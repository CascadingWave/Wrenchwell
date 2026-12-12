---
id: FDA-25
title: "Calibration and accuracy-check schedule: a PM that completes from the approved record"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-25 (F2.5); grounding G5 (FDA-25); Addendum PD26"
tag: PARTIAL
decisions: ["PD26", "PMS-01", "PMS-03", "PMS-22", "FD1", "PD5 (signature level interplay)"]
owner-overlap: "FDA-24 (register and no-schedule list), FDA-26 (the record), FDA-28 (fail does not complete), FDA-55 and R8 (floor list), FDA-36 (R7 review of an approved calibration)"
screens: ["pm/:id/edit (Completes from)", "work-orders/:id (Record calibration)", "inventory/calibration/:id"]
components: ["pm_schedule.completes_calibration_kind (M308)", "IPmCalibrationCompletion (Scheduling.Contracts) and PmCalibrationCompletion", "PmRecordCompletion completion core (extracted, behaviour unchanged)", "CalibrationService.ApproveAsync hook", "InventoryR4Jobs reminder (per kind, skips PM-covered)"]
---

# FDA-25 - Calibration and accuracy-check schedule

## Requirement

Each flagged instrument has a calibration PM, or an accuracy-check PM, with the written method (a procedure document pinned by revision, PMS-01) and the frequency set by the customer. The pack ships no interval. The due date uses the single expiry-and-reminder service (PMS-22); the customer may set a hard maximum from its written procedure. Acceptance (F2): an instrument with no PM appears on a "no schedule" list; a PM pins the procedure revision in force; reminders and escalation follow PMS-22. Priority: Must (Pack-1). Source: 21 CFR 117.165(a)(1), 117.165(b)(1) as cited in F2; INV-30; PMS-03, PMS-22. Ruling R-PM (PD26): the schedule is a PM that completes from the approved calibration record.

## Grounding

Tag: PARTIAL. This is a premise correction: F2 and INV-30 both say "calibration is a regulated PM"; as built, due is the record's `next_due`.

- Due today is `calibration_record.next_due`; status and reminders read the latest approved record (`Inventory/CalibrationService.cs:590-613`; `Inventory/InventoryR4Jobs.cs:257-290`, re-read). No PM or work order is created by a record (G5).
- PM form: regulated flag, hard maximum, citation, `ProcedureRevision` text, targets asset, class, location or flag; save-time refusals (`Scheduling/PmScheduleSupport.cs:94-101`, re-read).
- Completion of a PM by a signed record exists only for PMs with pack-owned `completion_sources` (`Scheduling/PmRecordCompletion.cs:152-250`, `Data/HandWritten/Run13FleetR3.cs:55-61`, re-read); a tenant PM has none and cannot set it.

## Design

- Additive `pm_schedule.completes_calibration_kind` (`calibration` or `accuracy_check`, null = completes as today; M308), set by a person on the PM form; validated at save (every resolved asset is a measuring instrument, else 422 `completes_record_requires_instrument`); a protected attribute of a regulated PM (proposal, person-only).
- The PM generates the work order (the calibration job). The work order shows "Record calibration" for the instrument; the record form opens with `sourceWorkOrderId`, the asset and the method text prefilled from the PM `ProcedureRevision`.
- On approval of a record with result pass or adjusted, in the approving transaction, `IPmCalibrationCompletion.CompleteAsync` completes the open cycle of each matching active PM instance for the asset (or opens one at the instance's due) through the shared completion core, as of the record's site-local performed date; `calibration_record.pm_cycle_id` is set once (unique); audit `scheduling.pmcycle.completed_by_record` with record type `calibration_record`. A fail completes nothing. A record naming a source work order of a PM cycle completes that cycle only; a mismatch is 422 `pm_cycle_not_for_instrument`.
- Two clocks (ruling): the record's `next_due` stays what status, KPI and report RW-CM-02 read; the PM's due drives the work orders and PM notice; both show with a mismatch flag. The core calibration reminder skips an instrument covered by a PM of the matching kind and reads the latest record per kind; the status reads next due from the latest `calibration` record and treats a failed latest record of either kind as overdue.
- "Signed" in PD26 is read as approved and sealed by a second person; if the per-record-type level (PD5) makes `calibration_record` Part 11 style, completion follows the signature in the same transaction (ruling).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): the cycle must see calibrations done in the calibration screen, or the floor list shows work that is already done [SME]. Calibration lens (Anil Raman persona): a routine accuracy check must not replace a yearly calibration due date [SME]. Floor lens (Rosalie Thibodeaux persona): save each instrument as it is done on a round [SME].

## Acceptance

### FDA-25-AC1: an approved pass completes the PM cycle
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, probe TH-12 with a regulated PM "TH-12 calibration" (customer interval 6 months, hard maximum 7 months, citation "customer procedure CAL-01", completes calibration), its open cycle due 2027-03-01, and a draft record by Dana Ortiz with result pass, performed 2027-02-27, next due 2027-08-27
- **When** Wei Chen (not the performer or recorder) approves the record
- **Then** the cycle completes as of 2027-02-27, `pm_cycle_id` is set on the record, one `completed_by_record` audit row exists, the instance's next due is recomputed by the PM engine, and the instrument status stays current

### FDA-25-AC2: a fail does not complete the PM; a missing link does not error (negative)
- **Given** a draft record with an out-of-tolerance as-found and no as-left (result fail) for TH-12, and a pass record for TH-13 which has no PM
- **When** Wei Chen approves each
- **Then** the TH-12 cycle stays open and due, nothing is completed, `pm_cycle_id` stays null; the TH-13 approval succeeds and completes nothing; a PM whose targets include a non-instrument cannot be given `completes calibration` (422 `completes_record_requires_instrument`) and a record naming a work order of another instrument's cycle is refused 422 `pm_cycle_not_for_instrument`

### FDA-25-AC3: replay and concurrency give one completion
- **Given** the draft record of AC1
- **When** two approvers approve at the same instant, then the approve call is replayed
- **Then** one approval seals the record, the other answers 409 `calibration_invalid_transition`, exactly one cycle completion, one audit row and one `pm_cycle_id` exist, and the unique index refuses a second record completing the same cycle

### FDA-25-AC4: change control and the two clocks
- **Given** the active regulated PM, a routine accuracy-check PM (completes accuracy check, monthly) on TH-12 and an approved accuracy check next due 2027-03-27
- **When** Priya Nair edits `completes calibration kind` on the active regulated PM, and the reminder job and the status function run
- **Then** the edit becomes a proposal (existing change control), TH-12's calibration next due is still 2027-08-27 (the accuracy check did not replace it), no duplicate storeroom reminder is sent for an instrument covered by a PM of its kind, and the no-schedule source shows a "next due differs from schedule" flag where the dates differ

### FDA-25-AC5: tenant isolation with a control
- **Given** Alpha's PM and instrument, Nadia Cole (administrator of Bravo, her own TH-12 and PM) and Ravi Menon (Alpha, Plant 2 only)
- **When** Nadia approves a Bravo record and Ravi reads the Alpha PM and record
- **Then** Bravo's approval completes only Bravo's cycle, Alpha's cycle is untouched, Ravi gets 404 with the same body on both; control: Wei Chen at Plant 1 reads the record, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA25_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
