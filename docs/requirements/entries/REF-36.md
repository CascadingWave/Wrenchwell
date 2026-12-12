---
id: REF-36
title: "Correction of the start record: date moved, now exceeds, exceedance removed"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-36 (F5-REF-36-1..4); grounding G3 (REF-36); R3 hand-off H5"
tag: PARTIAL
decisions: ["RR11", "RR12", "RR27", "RR29", "Run 12 S-series person-only guard"]
owner-overlap: "REF-14 and REF-24 (R2/R3: reversal and restatement feed this row), REF-30 and REF-35 (R3: start event, version), REF-03 (R1: provisional clock machinery is built there; R4 is its production caller), REF-73 (R7: verb names), PLT-58"
screens: ["refrigerant/exceedances/:id (clocks panel, decisions)", "refrigerant/confirm-tasks"]
components: ["ExceedanceRestatementJob", "ExceedanceCandidateJob", "ClockCorrectionService.CorrectSubjectClockAsync", "POST /clocks/instances/{id}/corrections", "POST /refrigerant/exceedances/{id}/decisions", "POST /refrigerant/confirm-tasks/{taskId}/dismiss", "review task template ref.exceedance_confirm", "work_order_clock columns (M251, M255)", "review_task outcome not_applicable (M254)"]
---

# REF-36 - Correction of the start record

## Requirement

**Correction of the start record.** If the addition behind a clock is corrected (date, quantity, appliance, full charge): (a) date moved: the due date is recomputed, the old one kept, both shown; (b) the correction makes an earlier non-exceeding result now exceed: a clock is created with start = the corrected addition date, flagged **late discovered**, and it may be overdue at once; (c) the correction removes the exceedance: the clock is **not deleted**; it is marked "start record corrected; not applicable" only after an approver records a decision and reason; open work orders stay. Every case notifies the configured roles. A rule or AI cannot perform (c).

Priority: Must (Pack-1). Source (F5): PMS-21; PR03 4.4; WOM-30; PLT-58. Open question: counsel, what the owner must do when a late discovery shows the window already passed (Q1); the product records and notifies, it does not answer.

## Grounding

Tag: PARTIAL. Source: G3 REF-36; R3 spec section 3.2 and hand-off H5.

- (a) A work order clock has a correction path (`DeadlineClocks.CorrectAsync`, `CorrectCoreAsync`, table `work_order_clock_correction` with old and new start and due, reason); `DueWithPausesAsync` recomputes keeping pauses. NO path exists for a clock whose subject is a review task or an asset (F5-REF-36-1): NET-NEW `CorrectSubjectClockAsync` over the same core.
- (b) R3 writes a candidate (`refrigerant.exceedance.candidate_found`) and creates nothing when a recompute or catch-up produces an `exceeds` with no record (RR11, conservative, Rulings for Scott). R4 turns the candidate into a task and lets a person confirm; the confirm creates the record and chain flagged late discovered.
- (c) `CloseSubjectClockAsync` has no actor check and `ClosedReasonText` is free text (F5-REF-36-2); R3 3.2: a superseded run that no longer crosses adds only an explanation line and nothing closes. R4 adds the flag, the task, the person-only decision and the closed-reason class `not_applicable_start_corrected`.
- R3 delivers `app.refrigerant_restatement` rows (old and new run and state per pair) and `refrigerant.status.restated`; R4 reads those rows for (a) and (c) (R3 offers no consumer interface).
- Roles are notified by manifest `notification_types` with `audience_role` (M214, FL32); the audit writer writes the actor kind on every row.
- Provisional clocks (REF-03) are built by R1 (`IProvisionalClockPort`); this row only proves the end-to-end path with the R4 caller (AC6).

## Design

- `ExceedanceRestatementJob` (cases a and c) with the decision table of spec 4.2; `ExceedanceCandidateJob` (case b). Both idempotent (correction `cause` unique key, one open task per template and subject).
- (a): `CorrectSubjectClockAsync` for each open clock of the chain, kind `start_record`, field `exceedance_date` untouched, `calc_recompute` addendum with old and new date, `clocks.clock.start_corrected`, notify `ref_clock_start_corrected`; the notice says so when the move shortens the due. If a recorded extension or an open pause exists nothing moves: the clocks are flagged and a task opens.
- (b): task `ref.exceedance_confirm` (subject the new run) and notice `ref_confirm_exceedance`; `POST /refrigerant/exceedances` with `confirmTaskId` creates the record with `late_discovered` true and start = the corrected addition's occurred-at date; the clock may be overdue at once and stays open and visible. Dismiss with reason needs `refrigerant.approve`. If another open chain exists for the appliance the task text says so.
- (c): flag `start_record_review_since`, task and notice `ref_clock_under_review` to the approver roles; decision entry kind `start_record_not_applicable` (approved: close with `not_applicable_start_corrected`, task outcome `not_applicable`; rejected or `start_record_keep`: clear the flag). Open work orders stay open in every outcome.
- Verb: `refrigerant.approve` through the record type's `clock_governance` (R7 may rename it to `decide_start` by changing that data).
- Actors: only a person; rule, import, sync-as-import, API key and AI are refused with `refrigerant.exceedance.action_refused` (own transaction).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance lead lens (Elena Marsh persona): a correction that quietly removes a clock is the worst outcome in an audit; she wants the clock to stay, with a named person and a reason when it stops applying [INF].
- Technician lens (Marcus Reyes persona): he fixes a typo in the quantity and expects the app to sort out dates; he must not be the one who closes a legal clock by accident [INF, U].
- Counsel items stay recorded (Q1): what a late discovery means is not a product decision.

## Acceptance

### REF-36-AC1: case (a) date moved, old and new both shown
- **Given** organization Alpha, appliance RK-1A (commercial refrigeration, full charge 100 lb), an exceedance with start 2027-03-01 and a repair clock due 2027-03-31, and no recorded extension
- **When** Marcus Reyes (`refrigerant.create`) corrects the addition date to 2027-02-25 (reversal and new entry) and the restatement job runs (it moves nothing: it flags the chain, opens one task for the roles and notifies `ref_clock_under_review`), and Elena Marsh (`refrigerant.approve`) then records the decision `start_record_move` (approved, reason 10 to 500)
- **Then** the repair clock start is 2027-02-25 and its due is 2027-03-27, the old start and due are kept in a `work_order_clock_correction` row of kind `start_record` with cause `restatement:<row id>` and `corrected_by` Elena, shown beside the new ones with `shortens` true, the record field `exceedance_date` still reads 2027-03-01 with a `calc_recompute` addendum, `clocks.clock.start_corrected` is written naming Elena and the restatement row as cause, the flag is cleared, and the roles of `ref_clock_start_corrected` are notified

> Amended 2026-11-24 (Orchestrator rulings F1398 and F1402, RS regulated record integrity): the restatement job never moves a regulated date; it flags the chain, opens one task and notifies, and a person with `refrigerant.approve` moves the clock with the decision `start_record_move` (correction `corrected_by` the person, never a system actor). Disclosed deviation from the original wording "the restatement job runs ... written with actor kind system".

### REF-36-AC2: case (b) now exceeds: task first, then a late-discovered clock that may be overdue at once
- **Given** an addition of 3 lb on 2027-02-20 to RK-1A that did not exceed, and no exceedance record for its root run
- **When** Marcus corrects the quantity to 23 lb, the recompute shows `exceeds` and R3 writes the candidate, and on 2027-04-05 Marcus confirms the task
- **Then** before the confirm NO record, work order or clock exists, one task `ref.exceedance_confirm` and one notice exist, and after the confirm exactly one exceedance record exists with `late_discovered` true and start 2027-02-20, the repair clock is due 2027-03-22 and is breached at the next job (red, open, nothing closed or moved), one unassigned repair work order exists, and `refrigerant.exceedance.created` carries `late_discovered` true

### REF-36-AC3: case (c) exceedance removed needs an approver; open work orders stay
- **Given** an exceedance with a running repair clock and an open repair work order, Tom Becker (planner, `work_orders.create`, no `refrigerant.approve`) and Elena Marsh (`refrigerant.approve`)
- **When** Marcus corrects an 18 lb addition to 8 lb so the result no longer exceeds, then Tom posts a decision `start_record_not_applicable`, then Elena posts it with reason "Quantity corrected after weigh-in; addition was 8 lb, see ticket 4471"
- **Then** after the restatement job the clock is still running and flagged `start_record_review_since`, a task and a notice reach the `refrigerant.approve` roles, Tom gets 403, Elena's decision closes the clock with `closed_reason_kind` `not_applicable_start_corrected` and writes `clocks.clock.not_applicable` with her id and reason, the repair work order is still open and unchanged, and no clock row was deleted (row counts equal)

### REF-36-AC4: a rule, an import or AI cannot perform (c) (negative)
- **Given** the flagged clock of AC3 and an API key, an automation rule and an import batch each acting as a person identity
- **When** each calls `POST /refrigerant/exceedances/{id}/decisions` with `start_record_not_applicable` and `POST /clocks/instances/{id}/corrections`
- **Then** every call is refused (403 `regulated_action_person_only`), `refrigerant.exceedance.action_refused` is written in its own transaction with the actor type, the clock and flag are unchanged, and no approval queue entry exists

### REF-36-AC5: a recorded extension or a pause stops the automatic move in case (a)
- **Given** an exceedance whose repair due was moved by a recorded extension, and a correction that moves the addition date
- **When** the restatement job runs
- **Then** the clocks are not moved, they are flagged under review, one task is opened for the roles, and `refrigerant.exceedance.start_record_changed` names case a with `moved: false`

### REF-36-AC6: undetermined rule set, provisional clock, convert, catch-up, candidate, confirm (end to end with R1)
- **Given** appliance RK-2 with rule set undetermined, 20 lb of a refrigerant the advisory marks likely covered, and Marcus posting an addition on 2027-03-01 that would exceed under the presumed set
- **When** the observer starts the R1 provisional clock, Elena sets the rule set effective 2027-03-01 through the R1 attribute path and converts the provisional clock with a reason, runs the R3 catch-up, and then confirms the candidate task
- **Then** before the convert only the provisional clock exists (no exceedance record), after the catch-up one candidate task exists, and after the confirm one exceedance record exists with `late_discovered` true, start 2027-03-01 and its own chain; the provisional clock rows stay readable with who, when and why

### REF-36-AC7: replay and concurrency
- **Given** the restatement of AC1 read twice by two workers, and two supervisors confirming the same candidate task at the same time
- **When** the jobs run again and both confirm calls arrive together
- **Then** exactly one correction row exists for the restatement row (unique cause), exactly one exceedance record, work order and clock exists, and the loser of the confirm race receives the winner's ids with `replayed` true

### REF-36-AC8: isolation with negative control
- **Given** Alpha's exceedance, Nadia Cole (administrator of organization Bravo) and Ravi Shah (Alpha, `refrigerant.approve` only at Depot South)
- **When** each posts a decision and a correction on Alpha's clock at Harbor Cold Store
- **Then** both get 404 with the same body and nothing changes; negative control NC1: Elena at Harbor posts the decision, 200; NC2: Elena reads the clock, 200

## Deferred

Counsel's answer on what an owner does after a late discovery (Q1) is not built. Correction of an exceedance record's protected header fields by addendum is the existing regulated addendum path; no new screen. The provisional clock decision, list and daily digest are R1's.
