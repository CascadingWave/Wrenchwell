---
id: HCF-49
title: "Rules and automation cannot sign or close regulated records"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-49; G1 HCF-49; Addendum section 1 premise"
tag: REUSE
decisions: ["HR28","HR1","PLT-60","RR29"]
owner-overlap: "HCF-19..25 (R2), HCF-48, Module J rules"
screens: ["Rules screen help text (existing)"]
components: ["ActionKinds closed four","RegulatedActorGate","record_sealed refusal","HealthcareR3GuardTests"]
---

# HCF-49 - Rules and automation cannot sign or close regulated records

## Requirement

A Module J rule may create a work order or send a reminder; it cannot enter a response, end an impairment, sign a restoration, mark a test passed or close a regulated record. F6 also said a rule may open a draft impairment; that is not built and not wanted (a person opens an impairment). Priority Must.

## Grounding

Tag: REUSE. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Rule actions are a closed four: `Data/HandWritten/Run4Automation.cs:287` `[Notify, Assign, SetField, CreateWorkOrder]` (DB CHECK 23514, `:57`); no action creates a pack record (`Automation/AutomationEngine.cs:438-440` only reads pack-record clocks).
- `set_field` is allow-listed by rule data and refuses `NeverSettable` (`AutomationEvaluator.cs:361`, `AutomationRuleValidation.cs:324`, `AutomationModel.cs:127`).
- A rule is `ActorKind.Rule`, source rule: refused on any regulated typed record by `RegulatedActorGate` (`Retention/PackRecordR12Support.cs:277-355`); imports `Imports/ImportService.cs:726`; closed records `record_sealed` (`:303-318`). No pack-record trigger event for rules (Run13RoundR5Tests FL23).

## Design

Tests only, no code. Table-driven: for each regulated Healthcare record type (impairment, response, restoration slot, test record, fire watch entry, agency records as they land) and each operation (end, respond, sign, mark passed, close, addendum) times sources rule, import_batch, sync, ai, system, API key: 403 `regulated_action_person_only` with exactly one `records.regulatedaction.refused` row and no row change; person with the verb succeeds (control); person without the verb 403 `forbidden`. Closed-set pin: `ActionKinds` has exactly the four. A rule created through the API with `set_field` on a Healthcare protected field is 422, a stored one is `denied_regulated`. Positive control: a notify rule and a create-work-order rule still work. Ruling for Scott (recorded): an impairment is opened by a person.

## Acceptance

### HCF-49-AC1: a rule cannot end an impairment (source acceptance)
- **Given** open impairment IMP-12 on the sprinkler at North Campus and rule "end impairment when work order closes" built through the API
- **When** the rule is saved and the work order closes
- **Then** the rule cannot be saved with an end action (422, no such action kind), nothing changes on IMP-12, and a rule "notify facilities lead when work order closes" is accepted (positive control)

### HCF-49-AC2: every non-person source refused (negative, table-driven)
- **Given** each regulated Healthcare write route and the six non-person sources
- **When** each combination is sent
- **Then** every one is 403 `regulated_action_person_only` with one audited refusal and no change, and a person without the verb gets 403 `forbidden`

### HCF-49-AC3: closed pin
- **Given** the rule action kinds
- **When** the structural test reads `ActionKinds`
- **Then** it equals notify, assign, set_field, create_work_order, and adding a fifth fails the test

### HCF-49-AC4: cross-org and replay
- **Given** a rule of org B naming an org A record id, and a refused request replayed with one operation id
- **When** the rule evaluates and the replay runs
- **Then** the org A record is untouched and not visible to org B, and the replay writes one refusal row

## Deviations and open points

None beyond the round spec section 11.

## Deferred

A rule-opened draft impairment (would widen a frozen Run 4 CHECK).

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
