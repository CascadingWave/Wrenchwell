---
id: SAF-27
title: "Inspector independence"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R3"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-27 (Must, Pack-1); CORE GAP G5; PLT-18; decision SFD1"
tag: PARTIAL
decisions: ["Addendum S9", "Addendum S12", "Addendum S13", "Addendum S26", "Addendum S27", "SFD1"]
owner-overlap: "PEN-26 separation-of-duties slot rule, PEN-29 scoped qualifications, SAF-34 authorized employees (R1), SAF-28, SAF-32, SAF-37 applicants (R5)"
screens: []
components: []
---

# SAF-27 - Inspector independence

## Requirement

Full source text of the row: "**Inspector independence.** At signing, the system **blocks** a user from performing or certifying the periodic inspection of a procedure if that user is a **user of that procedure**. In Pack-1 a user of the procedure is anyone listed as an authorized employee for it (SAF-34) or pinned as assignee on a work order that used it in the 12 months before the inspection. In Pack-2 it also includes anyone with a lockout record under it (SAF-37). The inspector must hold the "authorized employee" qualification. There is no override. If no eligible inspector exists, the system tells the administrator at the early-warning date so a qualified person (for example from another site or a contractor given the qualification) can be arranged. Extension point: PLT-18; **CORE GAP G5** (generic separation-of-duties rule). **Acceptance:** Given user A is listed on procedure P, when A is selected as inspector for P, then the sign action is refused with the reason."

Priority cell: Must (Pack-1). Source cell: REG [V] 1910.147(c)(6)(i)(A) ("an authorized employee other than the one(s) utilizing the energy control procedure being inspected"); OSHA directive paragraph 5.a and enforcement checklist item (inspector is authorized and not a user); SME:WF; CORE D2a pattern WOM-29. Open question cell: Definition of "utilizing" (time window, who counts) is not in the source. Small sites may have no eligible person (section 7, question 2).

## Grounding

Tag: PARTIAL. REUSE: separation-of-duties slot rule, block with no override, qualification check at signing. NET-NEW: the "user of the procedure" set as F1 defines it, the work-order-assignee set, the early-warning notice.

Evidence (G4):
- Slot rule `excluded_sets`, `procedure_ref_field`, `allow_override DEFAULT false` (`MIG/M095_SignaturesIdentitySignOff.sql`, `signature_slot_rule`); evaluation `RecordSigning.cs:~360-378` (`ExcludedAsync`); refusal text `SigningContracts.cs:72`: "You are authorized on this procedure and cannot sign this inspection."; refusal audited `records.signature.refused` (`RecordSigning.cs:343-345`).
- `procedure_user` today reads only `procedure_authorization` rows keyed by a text `procedure_ref` (`RecordSigning.cs:380-388`, `ProcedureUserAsync`), though the comment at `:358` says "authorized on (or assigned to)".
- `SeparationSets.All = [Performer, EarlierSigner, ProcedureUser]` (`SigningContracts.cs:91`), three sets, not four.
- Qualification checked at signing: `ForRecordTypeAsync(type.Code, slotNo, AtSigning)` (`RecordSigning.cs:247`), block mode refuses 409 `qualification_required` (`QualificationRequirements.cs:~340-352`); no override text `SigningContracts.cs:~73`.
- `document_pin` has `work_order_id` but no assignee join (G5 partial); scope matching of qualifications is stored but not evaluated (`QualificationRequirements.cs:~262-290`, `Qualifications.cs:277-299`).

SAF findings carried for this row (G4):
- F1 says authorized employees "(SAF-34)" are the exclusion set, but the code excludes `procedure_authorization` rows keyed by text; a second store apart from `app.qualification` scoped role `authorized` (PEN-29, `M097:43-46`). Ruling S12: the old store is NOT extended; the set is rebuilt over qualifications.
- "Inspector must hold the authorized employee qualification" works only as a type-level requirement until scope matching exists (S9, R1 builds the matching).
- Missing from the code: the 12-month assignee set, the lockout-applicant set (Pack-2), the `verifier` set (not needed here, WOM-29 stays in CloseoutService).

## Design

- Reuse the PEN-26 slot rule with the procedure-user set drawn from three sources (S12), evaluated at signing and again at selection of the inspector:
  1. authorized-employee qualifications: `app.qualification` rows with `scope_kind='document'`, `role_code='authorized'`, `scope_ref_id` = the procedure document, effective on the inspection date (SAF-34 rows, S9 matching);
  2. assignees of work orders that pinned the procedure (`app.document_pin.work_order_id` joined to the work order assignees) in the 12 months up to and including the inspection date (site-local; window start = inspection date minus 12 calendar months, inclusive; a pin on the day before the window starts does not count);
  3. applicants in lockout entries under the procedure (`pack_record_entry` kind `applied_device` by actor, on `lockout_record` records linked to the procedure) in the same window. Pack-2, same run, built by R5; until R5's table rows exist the set is empty, and the evaluator reads the entry table only if it exists.
- Core additions (generic, additive): new `SeparationSets` value `procedure_user` widened in meaning (the existing name is kept so slot data is unchanged); `ProcedureUserAsync` reads the three sources; the old `procedure_authorization` store is not extended and is not read for new packs. The refusal body carries `reason_set` in (`authorized_employee`, `work_order_assignee_12m`, `lockout_applicant`); the existing text is kept for the first value, and the other two use "You used this procedure in the last 12 months and cannot sign this inspection." and "You applied a lock under this procedure in the last 12 months and cannot sign this inspection."
- Slot data on `lockout_inspection` (SAF-28/32): slot 2 `certify`, `excluded_sets` [`procedure_user`, `performer`], `allow_override` false (hard block, SFD1). The field `performed_by` (user_ref) is checked by the same evaluator at save, 409 `inspector_not_eligible`, audited `records.inspection.inspector_refused`.
- Inspector qualification: a `qualification_requirement` (subject record type `lockout_inspection`, slot 2, `check_at` signing, enforcement block, `role_code` authorized, `scope_kind` document, `scope_ref_id` null meaning any document). The inspector must hold the authorized role on some procedure, but the evaluator above excludes them for this one. A contractor or a person from another site is given the qualification through SAF-34 and a sign-only account (PEN-25).
- Early warning (S12, S26): reminder log item type `no_eligible_inspector` (CHECK widening pattern `M099:206-210`, new migration number assigned at build) raised by the review task warn lead of `safety.proc_inspection` (first lead, 60 days before due). Query: holders of the inspector qualification in the organization minus the exclusion sets for that procedure and date. Zero eligible raises the notice to the Safety Coordinator role template (fallback administrators) naming the procedure and due date; it repeats at each later lead until an eligible person exists; no egress.
- Endpoint: `GET /pack-records/{id}/eligible-inspectors` (`pack_records.view`): candidates and, for `pack_records.edit` holders, excluded persons with `reason_set`. Slot signing uses `POST /pack-records/{id}/sign` (`pack_records.sign`).
- Audit: `records.signature.refused` (existing, in its own transaction as built), `records.inspection.inspector_refused`, `records.inspection.no_eligible_inspector`.
- Refusals (S27): rules, imports and AI cannot sign or select an inspector. RS: signatures, roles, audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a block with no override is what the rule text asks for; the product must say who is excluded and why, so the coordinator can find an outside inspector in time.
- Marcus Delacroix [SME]: fifty procedures with three eligible inspectors is a staffing problem the notice must surface sixty days out, not on the due date.

## Acceptance

### SAF-27-AC1: a listed authorized employee cannot inspect (source acceptance)
- **Given** procedure ECP-014 revision 1 with Alice Reyes holding a scoped qualification `authorized` on it (SAF-34), and an inspection record dated 2027-02-10 at Plant 1
- **When** Alice is selected as `performed_by`, and then tries `POST /pack-records/{id}/sign` for slot 2
- **Then** both are refused 409; the sign refusal reads "You are authorized on this procedure and cannot sign this inspection." with `reason_set` `authorized_employee`, `records.signature.refused` is audited, and no `record_signature` row exists

### SAF-27-AC2: the 12-month assignee window, with a control
- **Given** Carl Mensah, assignee of WO-5410 that pinned ECP-014 on 2026-09-14, and Bao Tran, assignee of WO-4977 that pinned it on 2026-02-09; both hold the `authorized` role on another procedure; inspection date 2027-02-10 (window 2026-02-10 to 2027-02-10)
- **When** each is selected as inspector and signs
- **Then** Carl is refused with `reason_set` `work_order_assignee_12m`; Bao (pin 2026-02-09, one day before the window) signs successfully; the same pins evaluated for an inspection dated 2027-02-08 would exclude Bao, proving the window is applied to the inspection date

### SAF-27-AC3: no override, no qualification (negative)
- **Given** Dana Okafor with `pack_records.sign` and Eli Park who holds no authorized qualification
- **When** Dana sends an override with reason "Small site, only option" for a user who is excluded, and Eli signs slot 2
- **Then** the override is refused 409 `override_not_allowed` (the slot rule has `allow_override` false) and Eli is refused 409 `qualification_required`; neither signs

### SAF-27-AC4: early warning when nobody is eligible
- **Given** the open task of ECP-014 due 2027-03-02 and exactly two organization holders of the inspector qualification, Alice (listed) and Carl (assignee of WO-5410 that pinned ECP-014 on 2026-09-14)
- **When** the warn lead at 60 days fires on 2027-01-01
- **Then** the Safety Coordinator receives `no_eligible_inspector` naming ECP-014 and 2027-03-02, `records.inspection.no_eligible_inspector` is written once, and after a contractor is given the qualification on 2027-01-05 the next lead (2027-02-01) raises no notice

### SAF-27-AC5: isolation with a negative control
- **Given** the open inspection record in Alpha, an administrator of organization Bravo, and an Alpha user without Plant 1 access
- **When** each calls `GET /pack-records/{id}/eligible-inspectors`
- **Then** both get 404 with the same body as an unknown id and see no candidate name; control NC1 an Alpha Plant 1 `pack_records.view` holder gets 200 with candidates only (no excluded names)

### SAF-27-AC6: audit atomic, concurrent signing
- **Given** two eligible inspectors Bao and Gina signing slot 2 at the same second, and a forced audit failure on the first
- **When** both requests run
- **Then** at most one signature exists (the second gets 409 `slot_already_completed`), and the audit failure leaves no signature row

## Deferred

The lockout-applicant set reads real data only when R5 (SAF-37 to 44) ships the lockout entries; it is built and tested here against fixture entries. Owner: R5 for the live data.

## Resolution (Run 12 R3)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters 6af8abc2 and 6ddf89b7 before R3; schema f5bfa931 (M122) and M123 in e43952f7; red tests by the QA Engineer subagent before the code 07bd87d3 and 6e4ad124; code e43952f7 (inspection engine), 082b0023 (marker guard, KPI version as a person-approved draft F743, release notes), daeea342 (screens); E2E run12-r3.
- Suites: unit 2481; integration Run12.R3* 69/69, whole INT/Run12 464/465 at the R3 checkpoint then SAF33_AC2 green after F740, Run9/Run6 regression 557/557, KPI/reporting 744/744 and 83/83 on the final calculator; structural sweep of every class scanning the touched files green; frontend 2192/2192; E2E run12-r3 3/3 + slowmo, run12-r1, run12-r2, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
