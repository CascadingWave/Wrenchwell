---
id: FDA-18
title: "Sanitation record contents"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-18 (F2.4); grounding G4 (FDA-18)"
tag: PARTIAL
decisions: ["WOM-48", "WOM-42", "D4", "PD1"]
owner-overlap: "FDA-17 (the PM), FDA-46 (R8 record quality), FDA-47 (R8 performer identity), FDA-54 report 3 (R8)"
screens: ["work-orders/:id (checklist, inspection kind)", "inspection-records/:id"]
components: ["food.pack.json checklist template food.sanitation_record (kind inspection)", "NothingFoundAsync (existing)", "ProducesInspectionRecord and inspection_record (existing)"]
---

# FDA-18 - Sanitation record contents

## Requirement

Each completed sanitation task stores: facility, equipment or area, occurred-at and recorded-at, performer, whether the equipment was taken apart, the agent and the concentration or setting used as actual values, the result of any customer-defined verification test (number and unit, or pass or fail), and any problem found. Acceptance (F2): a task cannot be completed with an empty required field; "nothing found" is an explicit one-tap value. Priority: Must (Pack-1). Source: 21 CFR 117.35(d)(1), (d)(2), 117.80(a)(5), (c)(1), 117.305(b), (f) as cited in F2; WOM-48. Open question Q6: which verification tests customers use.

## Grounding

Tag: PARTIAL. Source: G4 FDA-18; the record shape is per grounding, not re-read (`Data/HandWritten/Checklists.cs:368-440`).

- A checklist of `kind: inspection` produces the standard inspection record (`ProducesInspectionRecord`, `Work/ChecklistTemplateService.cs:107` per grounding): work order, asset, template and version, occurred-at and recorded-at, late flag and reason, inspector, equipment identifier as that day, result, readings with value, unit and in-tolerance flag.
- Customer steps: `check`, `number`, `pick_list`, `text`, `signature`. Required steps block Completed (409 `closeout_missing`, `Work/CloseoutService.cs:271-278`). "Nothing found" is explicit: `NothingFoundAsync` (`WorkOrderStepService.cs:539`) and the closeout finding.
- The record is frozen; a correction is a new superseding record (`SupersedesId`), not an addendum (same finding as HCF-16).
- Pack content could not carry choices or units until R5 added `choices` (R5 spec 3.3); the pack ships no unit.

## Design

- Template `food.sanitation_record` (`kind inspection`, `empty_allowed`, `starter true`): taken apart (check), agent (pick_list, no choices shipped), concentration (number, no unit shipped), verification test (number or check, no unit), problem found (check plus nothing found). Everything is a prompt; the customer lists its own agents, units and tests (Q6). No number, limit or frequency is shipped.
- No code is added: the standard inspection record, the late-entry rule (`workorders.late_margin_minutes`, WOM-42), nothing-found and the superseding correction are reused.
- Facility is the work order's site; equipment or area is the asset or location of the order; performer is the person who completed the steps.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Floor lens (Rosalie Thibodeaux persona): wet gloves, a phone in a sleeve; typed values will be wrong, so pick lists and one-tap nothing-found matter [SME]. Safety lens (Walter Fontaine persona): the record must not be editable after close; a wrong entry is fixed by a new record that leaves the first visible [SME].

## Acceptance

### FDA-18-AC1: an empty required field blocks completion; nothing found is one tap
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, work order WO-2101 (type Sanitation) on conveyor CV-3 with the sanitation record checklist, "Agent" required and empty, and Dana Ortiz
- **When** Dana completes the order, then picks the agent "Quat sanitizer (customer list)", taps nothing found on "Problem found", and completes again
- **Then** the first attempt is 409 `closeout_missing` naming "Agent" and storing nothing; the second completes, the problem step reads "nothing found" and the closeout finding is explicit

### FDA-18-AC2: actual values and a late entry are stored
- **Given** the late margin rule at 15 minutes, a concentration step in the customer's unit "ppm", and Dana recording at 14:10 for work finished at 13:00
- **When** she enters 200 ppm and a verification test of 5 ppm with occurred-at 13:00 and no late reason, then again with the reason "Phone offline in washdown"
- **Then** the first is refused 422 asking for the late reason and nothing is stored, the second stores the readings with their unit, occurred-at 13:00, recorded-at by the DB clock, `late_entry` true and the reason

### FDA-18-AC3: a correction is a new record and both stay visible (negative control on edit)
- **Given** the closed WO-2101 with its sanitation record and a wrong concentration
- **When** Dana tries to edit the closed step, then Lena Hart (food safety lead) records a correction as a new superseding record with a reason
- **Then** the edit is refused 409 (closed order's step), the correction exists with `SupersedesId` set, the first record is unchanged and both show in the history

### FDA-18-AC4: replay, actors and isolation
- **Given** the nothing-found action sent with operation id OP-181, an AI draft request to fill the steps, Nadia Cole (administrator of Bravo) and Ravi Menon (Alpha, Plant 2 only)
- **When** the action is replayed twice, the AI request is sent, and Nadia and Ravi read the record
- **Then** one nothing-found value and one audit row exist, the AI request is refused and fills nothing, Nadia and Ravi get 404 with the same body; control: Lena at Plant 1 reads the record, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA18_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
