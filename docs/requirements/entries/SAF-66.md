---
id: SAF-66
title: "Investigation and links"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-2)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-66; SAF-49, SAF-36, SAF-18; PEN-10, PEN-28; no core gap id"
tag: PARTIAL
decisions: ["Run 12 Addendum S5", "Run 12 Addendum S10", "Run 12 Addendum S18", "Run 12 Addendum S21", "Run 12 Addendum S22", "Run 12 Addendum S26", "Run 12 Addendum S27"]
owner-overlap: "SAF-11 incident log, SAF-65 privacy, SAF-49 permit program review (R2), SAF-36 refresher (R4), SAF-18 exception claim (R1), PEN-10 review task, PEN-13 regulated pack records, WOM-01 corrective work order"
screens: []
components: []
---

# SAF-66 - Investigation and links

## Requirement

Full source row text (verbatim):

| SAF-66 | **Investigation and links.** An incident can be assigned to an investigator, collect findings, create corrective work orders, and be closed with an approval. A closed incident takes addenda only. Specific incident types create follow-up items automatically: add to the permit program review list (SAF-49), a refresher task (SAF-36), a warning on the exception claim (SAF-18). | Should (Pack-2) | REG [V] 1910.146(d)(13); 1910.178(l)(4)(ii)(B); 1910.147(c)(7)(iii)(B); 1910.119(m)(1) (investigation of a covered incident; rest of (m) not read) | none |

## Grounding

Tag: PARTIAL (G5). REUSE: status list with a closing status, addenda after close, the signed approval slot with a status clearance rule, review tasks. NET-NEW: assignee as a user reference (S5a), findings field, the corrective work order path from a pack record, the follow-up service, the claim signal.

Evidence (G5; paths relative to C:\REPOS\Wrenchwell_run12):
- Status change and closing status: `ChangeStatusAsync` (`backend/src/Wrenchwell.Modules.Retention/PackRecordEndpoints.cs:35`); a regulated closed record takes addenda only (`PackRecordService`, `records.packrecord.reopened` event-catalog line 829, `M089` `tg_pack_record_guard` lines 96-99).
- Approval before close: slot rule `signer_role 'approver'` (`M095_SignaturesIdentitySignOff.sql:111`) and `status_clearance_rule` (`M095:339`; check at `RecordSigning.cs:1127-1154`).
- No pack-to-work-order creation path; nearest is the limit-set follow-up (`InstrumentsAndLimits.cs`); `work_order.source` CHECK is `('request','manual','template','failed_step','pm','follow_up','import')` (`M030:46`).
- The corrective work order routine `orders.CreateCorrectiveAsync` is used by inspections and calibration, not by pack records (`InspectionService.cs:460,900`, `CalibrationService.cs:265`; G4 SAF-31).
- The clock and review event allow-list is code and has no incident event (`ClockEventCodes.AuditEventOf`, `ClockRun9Contracts.cs:192-201`).

SAF findings (G5 SAF-66 section 4, plus this writer):
- SAF-66a: "closed incident takes addenda only" is exact only for a regulated type (AM-21, PEN-13); `safety_incident` is registered regulated true (SAF-11).
- SAF-66b: "create follow-up items automatically" assumes pack data can name an incident event; the allow-list is code. Resolved without changing it: a generic follow-up service reads a layout key `follow_ups` and runs inside `CreateAsync`, link add and `ChangeStatusAsync`.
- SAF-66c (writer): the SAF-18 "warning on the claim" creates no item; it is a read signal (Design), shown without free text.
- SAF-66d (writer): the F1 row does not say the approver must differ from the investigator; no ruling covers it, so it is an open question (spec section 10), not built.

## Design

- Statuses of `safety_incident`: `open`, `investigating`, `closed` (closing); closing needs the approval signature (slot 1 single, signer role `approver`, meaning `approved`, holder of the new `pack_records.approve` verb, S22) through a status clearance rule on `closed`; refusal 409 `status_clearance_required` "This incident needs an approval signature before it can be closed."
- Assignment: field `investigator` user_ref, editable by `pack_records.edit` while not closed; each change is audited as `records.packrecord.updated` with the field name; the assignee is notified (manifest type `safety_incident_assigned`, no free text).
- Findings: field `findings` text max 4000 (`detail_only`, SAF-65); after close only addenda.
- Corrective work orders: new `POST /pack-records/{id}/corrective-work-orders` (`pack_records.edit` and `workorders.create` at the site, `RequiresOperationId`), request `{title, description?, priority, assetId?, dueOn?}`, response `{workOrderId, linkId}`; the Retention module calls the Work module through a Contracts interface `ICorrectiveWorkOrders` that wraps `CreateCorrectiveAsync` with source `follow_up` (an existing CHECK value, no widening) and writes the `pack_record_link` (kind work order). No incident text is copied automatically; the work order shows "Linked safety record" to users who lack the view (404 on the target).
- Follow-ups: layout key `follow_ups` (data): `{code, when:{field, in:[…]}, requires_link?, target}` evaluated by `PackFollowUpService` (generic, no pack branch) at create, at link add and at status change; targets are `review_task` (template code) and `program_review_entry` (R2's `permit_program_review` service, S18); each is idempotent (a second evaluation finds the existing task or entry). Shipped data: type `unauthorized_permit_space_entry` with a linked permit adds the permit to the program review list; an incident of types `near_miss`, `property_damage` or `injury_or_illness` whose linked asset is in the asset class `powered_industrial_truck` creates the review task `truck_operator_refresher` (SAF-36, subject the incident record). Each creation writes `records.packfollowup.created` (new) with rule code and target; actor is the person whose action triggered it.
- Exception-claim warning (S10): Retention.Contracts interface `IIncidentSignals.RecentAsync(assetId, typeCode)` returns only `{typeLabel, occurredOn}` (no text, no people), consumed by SAF-18's claim screen; it is shown to users who can read the claim and is empty when no such incident exists. RS: it discloses that an incident of that type exists on the asset; the Orchestrator rules on exposure (spec section 10).
- Approval records: signature level simple; the record_signature rows, status clearance and `records.packsignature.signed` are as built (PEN-13, PEN-28).
- Audit events: `records.packrecord.updated`, `records.packrecord.status_changed`, `records.packrecord.closed`, `records.packsignature.signed`, `records.packaddendum.added` (existing); `records.packfollowup.created` (new); link event from R1.
- RS: isolation, audit, signatures (approval), roles (`pack_records.approve`), AI refusal.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: closing is a claim; an incident is closed with a named approval, and the follow-ups are tracked, not buried in a note.
- Marcus Delacroix [SME]: a corrective work order must go through the normal planner flow, not a side door.

## Acceptance

### SAF-66-AC1: Assign, collect findings, create a corrective work order, close with approval

- **Given** INC-0007 (type `unexpected_energization`, Press 4, Plant 2, America/New_York), investigator candidate Lee Park, approver Dana Ortiz holding `pack_records.approve`
- **When** on 2027-05-14 Lee is assigned and the status moves to `investigating`, findings "Interlock bypassed during die change" are saved, `POST /pack-records/{id}/corrective-work-orders` creates WO-1051 "Replace interlock on Press 4" due 2027-05-28, and on 2027-05-20 Dana signs the approval and the status moves to `closed`
- **Then** INC-0007 is `closed` with `closed_at` 2027-05-20, WO-1051 is linked and open in the normal planner flow, the audit has updated, status_changed (twice), packsignature.signed and closed rows, and the assignee notice contained no free text

### SAF-66-AC2: Cannot close without an approval; closed takes addenda only (negative)

- **Given** an incident `investigating` with no approval signature, and the closed INC-0007
- **When** Lee moves the first to `closed`; and Lee sends `PATCH` and `POST /pack-records/{id}/reopen` on INC-0007, then an addendum with reason "Root cause confirmed after supplier test"
- **Then** the close answers 409 `status_clearance_required` "This incident needs an approval signature before it can be closed."; the patch answers 409 `record_sealed` and the reopen 409 `record_sealed_regulated` ("A regulated record cannot be reopened."); the addendum is accepted and `GET .../effective` shows it with the original unchanged

### SAF-66-AC3: Follow-up items by incident type, once

- **Given** incident INC-0008 type `unauthorized_permit_space_entry` linked to permit CS-0031 at Plant 2, incident INC-0009 type `near_miss` on asset "Forklift 12" (class `powered_industrial_truck`), and INC-0007 on Press 4
- **When** each is created and the follow-up service runs again on the same record
- **Then** CS-0031 appears once on the permit program review list with INC-0008 as the reason; one review task `truck_operator_refresher` exists on INC-0009; INC-0007 creates neither; the claim screen for Press 4 shows "An incident of type unexpected energization was recorded on 2027-05-12" with no free text; each creation wrote `records.packfollowup.created`; the second run creates nothing

### SAF-66-AC4: Tenant isolation with negative control

- **Given** INC-0007, WO-1051 and the follow-up tasks in Alpha, an Administrator of Bravo, and an Alpha supervisor at Plant 1
- **When** each calls `GET /pack-records/{id}`, `POST /pack-records/{id}/corrective-work-orders` and `GET /reviews/tasks?subject={id}`
- **Then** all answer 404 with the same body as an unknown id and show no row; NC1 Lee reads the record (200) and NC2 Lee creates a corrective work order (201)

### SAF-66-AC5: Audit in the same transaction and idempotent corrective work order

- **Given** a corrective work order request with `X-Client-Operation-Id` 0192f0aa-0066-7000-8000-000000000066 and a forced audit failure case
- **When** it is sent twice, and the failing case is run
- **Then** one work order and one link exist (second call returns the same ids, 200); in the failing case neither the work order nor the link exists

### SAF-66-AC6: Concurrent close attempts

- **Given** an incident with an approval signature at record_version 5 and two users sending the status change to `closed` in the same second
- **When** both requests arrive
- **Then** one succeeds, the other gets 409 with the current version, and exactly one `records.packrecord.closed` row exists

## Out of scope here

Root cause methods and report templates; automatic corrective work orders without a person. The permit program review record itself (SAF-49, R2) and the refresher task content (SAF-36, R4).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Close needs the approval slot (F909, layout message R6-D1); a corrective work order is person-only (F920) and refused on a closed incident (F980); the generic link route on a closed incident is carried as Tier 2 (F990).
