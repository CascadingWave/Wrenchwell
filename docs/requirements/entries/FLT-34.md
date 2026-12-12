---
id: FLT-34
title: "Defect reported by someone else or found mid-day: request to report with hold"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-34 (F4-D); grounding G2 (FLT-34); section 7 and the F4 open question on the driver's signature"
tag: PARTIAL
decisions: ["FLD1", "Addendum FL11", "Addendum FL23", "WRQ-02", "WRQ-09", "SAF-67 (pattern, not copied)"]
owner-overlap: "FLT-23, FLT-28, FLT-30, WRQ-02 (requests), WRQ-09 (safety routing), WOM-14, Run 12 SAF-67 (incident conversion, M130)"
screens: ["Convert to defect report (action on the existing request detail screen)"]
components: []
---

# FLT-34 - Defect reported by someone else, or found mid-day

## Requirement

**Defect reported by someone else, or found mid-day.** The source covers defects "discovered by or reported to the driver". A mechanic, dispatcher or customer can report a defect on a vehicle through its QR page (a request, WRQ-02 rules). It creates the same hold and certification flow (FLT-28, FLT-30), with source "reported by", and attaches to the driver's next report. Safety-flagged requests keep WRQ-09 routing. Extension point: WRQ-02, WRQ-09, WOM-14.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.11(a)(2)(i); CORE WRQ-02, WRQ-09; SME:TB, RT

Open question (F4 file): Does a defect reported by a non-driver need the driver's signature? (counsel)

## Grounding

Tag: PARTIAL. REUSE: request intake by staff and public link, asset code lookup, safety-concern routing and escalation, hold sources `request` and `defect_report`, link kinds. NET-NEW: a generic request-to-pack-record intake keyed by layout, the hold and certification wiring, the "reported by" source, the attach to the next report.

- Staff request `POST /requests` with `AssetId`, `SafetyConcern` (`RequestContracts.cs:13-24`); public `POST /public/intake/{token}/requests` with `AssetCode`, `SafetyConcern` (`PublicSubmission` `:163-176`), asset lookup `GET /public/intake/{token}/assets/{code}` (`PublicIntakeEndpoints.cs:83`); the Operator holds `requests.create`.
- WRQ-09 routing: safety flag, escalation job `RequestSafetyEscalation` (`RequestSafetyEscalation.cs:1-55`), second reviewer, fallback reviewer.
- Conversion: to a work order (`RequestConversion`); to an incident only for safety concerns: `ConvertToIncidentAsync` (`RequestConversion.cs:144-190`, route `RequestEndpoints.cs:61`), status `converted_to_incident` with `converted_pack_record_id` (M130:60-74; 12-status CHECK `RequestStateTable.cs:25-28`), calling the incident type by name through `IIncidentIntake` (`SafetyR6Registration.cs:25`).
- Hold sources `request` and `defect_report` allowed (`M099:415`); requests carry no hold link and no defect category (no `hold` in `Work/Request*.cs`).

Findings:
- F4-FLT-34-a: "creates the same hold and certification flow": no request path places a hold today; placing needs `assets.edit` (`Holds.cs:50`), which a requester or technician lacks.
- F4-FLT-34-b: the request-to-pack-record conversion is incident-named in core (route, status `converted_to_incident`, `IIncidentIntake`); reusing it for defects would mislabel the status, and it is a pack-specific branch in core that Fleet must not copy (ruling FL11).
- F4-FLT-34-c: "QR page (a request, WRQ-02 rules)": the QR landing `/a/:code` is behind sign-in; anonymous public intake uses a per-site link token with an asset code, not the vehicle label.
- F4-FLT-34-d: "attaches to the driver's next report": no link from a request to a later report exists; `pack_record_link` kind `pack_record` carries it.

## Design

- Generic additive intake (no pack id in core): manifest key `request_intake_targets`, item `{ code, record_type: "fleet_dvir", layout, applies_to_class: "vehicle", source: "reported_by", status_label }`; handler registers targets; one service `IRequestRecordIntake.ConvertAsync(requestId, targetCode)` resolves the target by data. New request status `converted_to_record` (additive CHECK widening on the request status list, new migration, number assigned at build; the incident status and route stay unchanged); the existing `converted_pack_record_id` column carries the id. Route `POST /requests/{id}/convert-to-record` with body `{ targetCode, defects[] }`, permission the same verb as the incident conversion route (verify at build; reviewers only).
- Result: a `fleet_dvir` record with layout field `source = reported_by`, `reported_by` (the request's requester, or text for a public submission), `defect` entries from the request (group, item, description, photo), status `reported` (closing, no driver signature; the converting person is the entering user; a working default pending counsel: no non-driver signature is required, the record is marked "reported, not signed by a driver"). It then runs the same type rules as FLT-23: one hold per defect (`defect_report`, source ref the defect entry), work orders (FLT-27), notices, the certification flow (FLT-28, 29), late rules (occurred_at defaults to the request's created time).
- Who converts: a person with the request review verb converts a public or any request. For an authenticated staff request on a vehicle flagged `defectReport = true` in the body (checkbox on the QR request form, `requests.create` as built), the request service calls the same intake in the same transaction when site setting `fleet.dvir.request_auto_convert` is true (default true; table `pack_site_setting`); a public anonymous submission is never auto-converted (it cannot place a hold without a person). WRQ-09 routing is unchanged (a safety-flagged request still goes to its reviewer and escalation).
- Attach to the driver's next report: when a driver posts a `fleet_dvir` for the vehicle, every `reported_by` report of that vehicle whose holds are active is linked (`pack_record_link` kind `pack_record`) and listed on the start screen ("Reported by others: 1 open"); no hold or defect is duplicated; the driver's own report is not blocked by it.
- Audit (same transaction): `work.request.converted_to_record` (request, record, target code), `fleet.dvir.reported_by_recorded` (vehicle, source, defects), plus `assets.hold.placed` per defect. Retention: `fleet_dvir` follows FLT-22. RS: audit, roles (internal hold entry, no `assets.edit` for the requester), isolation (the request and the record share the organization and site).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a mechanic or dispatcher who sees a crack must be able to hold the truck without needing a driver; the flow after that is the same [INF].
- Walter Fontaine [SME]: an anonymous link must never be able to ground a vehicle by itself; a person converts [INF].

## Acceptance

### FLT-34-AC1: a staff request creates a reported-by report with hold (source acceptance)
- **Given** dispatcher Priya Okonkwo (authenticated, Operator role) on 2027-03-08 at 11:15 America/Chicago, tractor T-114, `fleet.dvir.request_auto_convert` true
- **When** Priya submits a request on T-114 with `defectReport = true`, description "Fifth wheel lock looks cracked", group coupling devices
- **Then** a request exists with status `converted_to_record`, a `fleet_dvir` record with `source = reported_by` and status `reported` exists, one active hold (source `defect_report`) is placed, the defect shows "Review first", a work order is created (FLT-27), and `work.request.converted_to_record` and `fleet.dvir.reported_by_recorded` are audited in the same transaction

### FLT-34-AC2: a public submission waits for a person
- **Given** the site intake link and a customer submitting on T-114 with the asset code
- **When** the request arrives, and later reviewer Sofia Lindqvist converts it
- **Then** before conversion no hold exists and the request is an ordinary request (WRQ-09 routing applies if safety-flagged); after Sofia's `convert-to-record` the record and hold exist and the request is `converted_to_record`; converting twice is refused 409 `request_already_converted`

### FLT-34-AC3: certification flow and the driver's next report
- **Given** the reported-by record of AC1 with its hold
- **When** driver Jamal Reyes posts his next report for T-114 on 2027-03-09, and Sofia later certifies the defect `repaired` against a Completed work order
- **Then** Jamal's report is linked to the reported-by record and his start screen listed "Reported by others: 1 open" before he posted; the hold clears only by Sofia's certification (FLT-28); the reported-by record needs no driver signature

### FLT-34-AC4: the requester cannot place a hold by other means (negative)
- **Given** Priya has no `assets.edit`
- **When** she calls `POST /holds` directly, and posts the request with `defectReport = true` on a vehicle of a class without a registered intake target
- **Then** the direct hold is 403, the second request is stored as an ordinary request (no hold, no record) with no error about the flag, and the incident route and status `converted_to_incident` are unchanged for safety incidents

### FLT-34-AC5: isolation with negative control
- **Given** Alpha's request and record and a request reviewer of organization Bravo, and an Alpha reviewer at Depot South only
- **When** each calls `POST /requests/{id}/convert-to-record` and reads the record
- **Then** both get 404 with the unknown-id body, nothing is created; negative control NC1 (Sofia at Depot North converts, 200) and NC2 (Sofia reads the converted record)

### FLT-34-AC6: all-or-nothing conversion
- **Given** a forced failure of the hold placement after the record row is written
- **When** Sofia converts the request
- **Then** the request stays in its prior status, no record, hold or work order is stored, and a retry with the same `X-Client-Operation-Id` succeeds with exactly one record
