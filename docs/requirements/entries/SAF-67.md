---
id: SAF-67
title: "Report from the field (request link or QR)"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-67; core WRQ-02, WRQ-09, WRQ-12; open question 'whether anonymous incident reports are allowed at all'"
tag: PARTIAL
decisions: ["Run 12 Addendum S21", "Run 12 Addendum S22", "Run 12 Addendum S26", "Run 12 Addendum S30", "F1 SFD7"]
owner-overlap: "SAF-11 incident log, SAF-65 privacy, WRQ-02 intake link and QR, WRQ-09 safety escalation, WRQ-12, WOM-01 request conversion"
screens: ["Request detail (Convert to incident action)"]
components: []
---

# SAF-67 - Report from the field (request link or QR)

## Requirement

Full source row text (verbatim):

| SAF-67 | **Report from the field.** A near-miss or unsafe condition can be reported through the request link or QR (WRQ-02). A report marked safety concern follows WRQ-09 and goes to reviewers; the reviewer can convert it to an incident record (SAF-11) with the original request kept. Anonymous reports show minimal data back to the submitter. | Should (Pack-1) | CORE WRQ-02, WRQ-09, WRQ-12; SME:RT, WF | Whether anonymous incident reports are allowed at all |

## Grounding

Tag: PARTIAL (G5). REUSE: the intake link and QR (WRQ-02), the safety concern flow (WRQ-09: straight to New, reviewers notified at once, decline needs a second reviewer, escalation). NET-NEW: the convert-to-incident action with the request kept. Anonymous mode is NOT built: Addendum S21 rules anonymous reports are not allowed (conservative; recorded for counsel, S30).

Evidence (G5; paths relative to C:\REPOS\Wrenchwell_run12):
- Link and QR: `app.intake_link` (`backend/src/Wrenchwell.Data/Migrations/Sql/M033_*.sql:7`), QR served once (`IntakeLinkService.cs:417-426`), public submit `PublicIntakeService.SubmitAsync` (`:332`).
- Safety concern: status goes straight to New (`PublicIntakeService.cs:392`), reviewers notified (`:424` `SafetyFlaggedAsync`), decline needs a second reviewer (`pending_second_review`, `RequestStateTable.cs:13`), escalation (`RequestSafetyEscalation.cs:23-60`).
- Convert target is a work order only: `RequestConversion.ConvertAsync` (`backend/src/Wrenchwell.Modules.Work/RequestConversion.cs:41`); status `converted` requires `converted_work_order_id` (`ck_work_request_converted`, M033:181); the status list is a CHECK of 11 values (M033:131,321-322).
- Email and name are mandatory on the public form: "Enter an email address. A phone number alone is not accepted; we send the confirmation link by email." (`PublicIntakeService.cs:345`) and "Enter your name." (`:350`).
- Technician and requester roles can create requests (`TenantProvisioning.cs:60`).

SAF findings (G5 SAF-67 section 4, plus this writer):
- SAF-67a: "anonymous reports show minimal data back to the submitter": the form needs name and email; the F1 open question is answered by S21: anonymous reports are not allowed. The "minimal data back" half is kept as: the submitter's confirmation shows only the reference number and a neutral status.
- SAF-67b: "the reviewer can convert it to an incident": no convert action exists and `converted` is bound to a work order. Resolved: additive status `converted_to_incident` and column `converted_pack_record_id`, not the work order column (S21).
- SAF-67c (writer): the request text stays visible to anyone who may read the request, so conversion adds a private record but does not hide the original text; recorded as an RS privacy note for counsel.

## Design

- Additive (one new migration, number assigned at build): `app.work_request.converted_pack_record_id uuid null` with a composite FK (org_id, id) to `app.pack_record`; the status CHECK widened from 11 to 12 values by `converted_to_incident`; `ck_work_request_converted` kept for `converted`, and a new check `ck_work_request_converted_incident` requires `converted_pack_record_id` when status is `converted_to_incident`. Request state table gets the transition `convert_to_incident` from the reviewable states (as built, new and in review) to `converted_to_incident`.
- Endpoint: `POST /requests/{id}/convert-to-incident` (`requests.triage` and `pack_records.create` at the request's site, `RequiresOperationId`), request `{incidentType, severity?, occurredAt?}` (incidentType a code of the `safety_incident_type` list), response `{requestId, incidentId}`. The Work module calls Retention through a Contracts interface `IIncidentIntake` (boundary rule `ModuleReferenceTests`), which creates the incident through `PackRecordService.CreateAsync`: type, site, asset or location from the request, `occurred_at` defaults to the request's submitted time (editable), `what_happened` copied from the request text up to the cap (a longer text is refused with 422 `fields_invalid` naming the cap; the reviewer shortens it in the incident), the reporter name goes to `people_involved` only if the reviewer adds it. The request is kept with all history; a `pack_record_link` ties the incident to the request id (R1 link route).
- Refusals: request not flagged safety concern 422 `request_not_safety_concern` "Only a request marked as a safety concern can be converted to an incident."; request already converted (to a work order or an incident) 409 `request_already_converted` "This request has already been converted."
- Anonymous: not allowed. The public form keeps its required name and email (no change). A structural test pins that the intake form has no anonymous toggle; the submitter confirmation page shows the reference number and the neutral status "Received" and never the incident.
- Visibility: the new incident follows the SAF-65 rule at once; a request reviewer without the view of the type cannot open the incident (404) while the request stays visible to request readers.
- Notification: no new type; WRQ-09 notices continue. After conversion the reviewers' alert is resolved as built; the Safety Coordinator gets `safety_incident_reported` (S26, SAF-11) with no free text.
- Audit events: `requests.request.converted_to_incident` (new, same transaction as the incident create), `records.packrecord.created` (existing).
- Retention: request retention as built; the incident per SAF-11.
- Screens: Request detail gets the action "Convert to incident" visible to holders of both verbs.
- RS: privacy, isolation, audit, roles. Anonymous reports: counsel question recorded (S21, S30).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: the technician reports from a phone with one hand; the existing link and QR do that and stay as they are.
- Walter Fontaine [SME]: the reviewer keeps the original report intact; the incident is the controlled record.
- Terrence Boudreaux [SME]: near-misses on trucks and trailers come in through the same link; the asset on the request carries over.

## Acceptance

### SAF-67-AC1: A safety concern report is converted and the request is kept

- **Given** Alpha, request REQ-0412 submitted through the QR on 2027-06-02 by Tom Ware (name and email given) with safety concern ticked, "Guard missing on conveyor 3", asset Conveyor 3 at Plant 1 (America/Chicago), reviewer Dana Ortiz (`requests.triage`, `pack_records.create`)
- **When** Dana sends `POST /requests/{id}/convert-to-incident` with incidentType `unsafe_condition` on 2027-06-02 at 14:10 local
- **Then** a `safety_incident` exists at Plant 1 on Conveyor 3 with occurred_at defaulted to the submission time, REQ-0412 has status `converted_to_incident` with its original text, history and attachments intact, the link between them exists, and the audit has `requests.request.converted_to_incident` and `records.packrecord.created`

### SAF-67-AC2: Refusals (negative)

- **Given** a request without the safety concern flag, and REQ-0412 already converted
- **When** Dana converts each
- **Then** the first answers 422 `request_not_safety_concern` "Only a request marked as a safety concern can be converted to an incident."; the second answers 409 `request_already_converted` "This request has already been converted."; no incident row and no audit row is written for either

### SAF-67-AC3: Anonymous reports are not allowed

- **Given** the public intake form of Alpha
- **When** a visitor submits with the name empty, then with the email empty and a phone number only
- **Then** the first answers "Enter your name." and the second "Enter an email address. A phone number alone is not accepted; we send the confirmation link by email."; no request is created; the confirmation of a valid safety concern submission shows the reference number and the neutral status "Received" only

### SAF-67-AC4: Tenant isolation with negative control

- **Given** REQ-0412 and its incident in Alpha, an Administrator of Bravo, and an Alpha technician who can read the request but not the incident
- **When** Bravo calls `POST /requests/{id}/convert-to-incident` and `GET /pack-records/{incidentId}`, and the Alpha technician calls the incident read
- **Then** Bravo gets 404 with the same body as an unknown id on both; the technician gets 404 on the incident and 200 on the request; NC1 Dana reads the incident (200) and NC2 Dana converts another flagged request (200)

### SAF-67-AC5: Audit in the same transaction and idempotent convert

- **Given** a convert request with `X-Client-Operation-Id` 0192f0aa-0067-7000-8000-000000000067 and a forced audit failure case
- **When** it is sent twice, and the failing case is run
- **Then** one incident and one `requests.request.converted_to_incident` row exist (second call returns the same ids, 200); in the failing case the request status is unchanged and no incident row exists

### SAF-67-AC6: Concurrent reviewers

- **Given** two reviewers converting REQ-0420 in the same second, one to an incident and one to a work order
- **When** both requests arrive
- **Then** one succeeds and the other gets 409 `request_already_converted`; the request ends in exactly one converted state

## Out of scope here

Anonymous incident reports (not allowed; counsel question recorded). Photo attachments moving from the request to the incident (the request keeps them).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- A request becomes an incident only through a person (IIncidentIntake, person-only gate F979), conversions locked FOR UPDATE, a converted request answers already_converted (F921).
