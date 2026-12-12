---
id: FLT-55
title: "Rules cannot act on regulated fleet records"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R5"
status: Resolved
source: "F4 file row FLT-55 (no FG id); grounding G4 (FLT-55)"
tag: REUSE
decisions: ["FL1", "FL23", "FLD7", "Run 12 Addendum S27"]
owner-overlap: "SAF-71 (matrix), PLT-58 and PLT-60 (rule limits), FLT-59 (notices), FLT-30 (hold, PEN-37), FLT-54"
screens: []
components: []
---

# FLT-55 - Rules cannot act on regulated fleet records

## Requirement

**Rules cannot act on regulated fleet records.** A rule (PLT-55 to PLT-61) cannot sign, certify, approve or close a DVIR, a certification, a periodic inspection report or an out-of-service order, cannot lift a hold, and cannot move a due date or maximum. A rule may notify (for example a defect on a "review first" group notifies the shop lead) and may create a work order through the allowed action list. **Acceptance:** Given a rule that tries to set a DVIR certification, when it runs in dry run, then it is refused.

Priority (F4 file): Must (Pack-1)

Source (F4 file): CORE PLT-58, PLT-60; DEC D5 (no auto-assignment)

Open question (F4 file): none

## Grounding

Tag: REUSE. REUSE: the rule evaluator's regulated gate, the dry run outcome, the allowed action list, the hold person-only check. NET-NEW: none in code (data and the test matrix). Ruling FL23: rules get NO pack-record trigger; a notification on a DVIR defect is sent by the service through the notifier (FLT-59).

- Rule action kinds are only notify, assign, set_field, create_work_order (`V.ActionKinds`, M055 CHECK). On a regulated subject only notify runs; anything else is `denied_regulated`: `Automation/AutomationEvaluator.cs:357` (`if (facts.Regulated) return V.ReasonDeniedRegulated;`).
- Unknown subject types are regulated (fail closed): `AutomationEvaluator.cs:99` (G4-B10). Known subjects: work_order, asset, inspection_instance, pm_cycle (`Automation.Contracts/AutomationTriggerEvents.cs:36-39`); `pack_record` is not known, so it is regulated.
- `set_field` and `assign` only on work orders: `AutomationEvaluator.cs:358`. A rule cannot sign, approve, certify, close, or change a status, clock or due date: `:340` (K138). Dry run: `AutomationEvaluator.cs:324` (`DryRunCondition`), outcome `V.OutcomeDryRun`.
- No pack-record trigger exists: registry `AutomationTriggerEvents.cs:21-30` (work order created, approved, completed, held; checklist step failed; asset status changed; inspection failed; pm cycle missed; request converted; synthetic ones).
- Holds are a separate service: `Assets/Holds.cs:168` (`if (!IsPerson) throw ... PersonOnly`).

Spec-accuracy findings:
- F4-FLT-55: "a rule may notify, for example a defect on a review-first group notifies the shop lead": a rule cannot trigger on the DVIR (a pack record). Ruling FL23: no pack-record trigger is added; the DVIR service sends that notice through the notifier (FLT-59). A rule can still fire on `WorkOrderCreated` of the defect work order and notify; that is the only rule path for it.
- F4-FLT-55: "cannot lift a hold" is enforced in `HoldService`, not in the rule evaluator; the rule evaluator never reaches it (no action kind lifts a hold). Both are tested.

## Design

- No code. Data: Fleet record types stay `regulated: true` (FLT-54); `pack_record` stays outside the evaluator's known subjects (structural test fails if `pack_record` or a Fleet subject is added to `AutomationTriggerEvents`, naming it).
- Test matrix (data driven over Fleet regulated types and over the rule action kinds notify, assign, set_field, create_work_order): a rule whose subject or target is a Fleet regulated record is evaluated in dry run and live; every non-notify action is `denied_regulated`; the rule definition save with a trigger on a pack record event is refused (unknown trigger, existing validator). A rule on `WorkOrderCreated` of a defect work order with action notify runs and writes its normal rule log.
- The rule cannot reach: sign, certify, approve, close (`pack_records.sign`, `pack_records.approve` are person routes), lift hold (`HoldService`), move due date or maximum (PM routes need `approve`, AI and rule refused), edit retention.
- Audit: the existing rule log row (outcome `denied_regulated` or `dry_run`) is written in the evaluator transaction; the existing `records.regulatedaction.refused` row is written when a rule-sourced write reaches a pack-record route with source `rule`. No new event. RS: roles, audit (no ruling touched beyond FL23, which this entry only verifies).
- Onboarding note on the rules screen help text (string in core/strings): "Rules may notify and create work orders; they never sign, certify, lift a hold or move a date."

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a rule that quietly marks a repair unnecessary would end the shop's trust in the hold; refusal must be loud in the rule log.
- Marcus Delacroix [SME]: notify on the defect work order is enough for the planner; do not give rules a way into the DVIR.

## Acceptance

### FLT-55-AC1: rule setting a DVIR certification is refused in dry run (source acceptance)
- **Given** organization Alpha, a rule "Auto-certify brake defects" with subject DVIR certification "CERT-0042" of vehicle "TRK-14" and action `set_field` (outcome = repaired), and the rule in dry run mode
- **When** the evaluator runs it on 2027-03-02 at 18:20 America/Chicago
- **Then** the outcome is refused with reason `denied_regulated` (not `dry_run` success), no certification field changed, and the rule log shows the refusal

### FLT-55-AC2: live rule cannot sign, close, lift a hold or move a date (negative)
- **Given** a rule set to live with actions targeting: sign DVIR "DVIR-2027-03-02-T14", close out-of-service order "OOS-0007", lift the PEN-37 hold on TRK-14, and move the periodic PM due date from 2027-09-30 to 2028-01-31
- **When** each fires on a test event
- **Then** each is refused (`denied_regulated`, or rejected at save because the action kind does not exist), the hold is still active, the DVIR is unsigned, the PM date is 2027-09-30, and the rule log has one refusal row per attempt; a rule-sourced write that reaches a pack-record route answers `403 regulated_action_person_only` with `records.regulatedaction.refused` source `rule`

### FLT-55-AC3: rule may notify and create a work order (allowed path)
- **Given** a rule on trigger `WorkOrderCreated` for work orders of type "DVIR defect" whose custom field group is `brakes`, with actions notify role "Shop lead" and create_work_order "Brake follow-up inspection"
- **When** work order WO-3011 of that type is created on 2027-03-02
- **Then** the Shop lead at the site is notified, one follow-up work order is created, both with the rule log rows `executed`, and the follow-up has no assignee (D5)

### FLT-55-AC4: no pack-record trigger (negative)
- **Given** the trigger registry
- **When** an administrator saves a rule with trigger "pack record created" for type `dvir`
- **Then** the save is refused with the unknown-trigger error and nothing is stored; the structural test shows `pack_record` is not in the known subjects

### FLT-55-AC5: isolation with negative control
- **Given** Alpha's rule "Notify shop lead on brakes" and Bravo's administrator
- **When** Bravo lists rules, opens Alpha's rule id, and sends a dry-run of it
- **Then** the list shows only Bravo rules and the other two answer `404` with the unknown-id body; control NC1 (Alpha administrator sees the rule, 200) and NC2 (a Bravo rule on Bravo work orders runs, and notifies only Bravo users)

### FLT-55-AC6: audit
- **Given** the refused dry run of AC1
- **When** it completes
- **Then** the rule log row (rule id, subject, action, outcome `denied_regulated`, evaluated-at) is committed in the same transaction as the evaluation; a forced failure of the log insert fails the evaluation call

## Deferred

None. A rule trigger on pack records is deliberately not built (ruling FL23); if a later run wants it, it is added as notify-only and unknown subjects stay regulated.
