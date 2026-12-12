---
id: SAF-11
title: "Incident and near-miss log (minimum)"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-11 (crosswalk line 33); decision DR3; PR01 R-06; core gap G13 via SAF-65; core WRQ-09, RPT-20, PLT-22"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S5", "Run 12 Addendum S21", "Run 12 Addendum S22", "Run 12 Addendum S25", "Run 12 Addendum S26", "Run 12 Addendum S30"]
owner-overlap: "SAF-65 privacy, SAF-66 investigation, SAF-67 field report, SAF-70 dashboard, SAF-49 permit review, SAF-36 refresher, SAF-18 exception claim, WRQ-09, RPT-20, WOM-42"
screens: ["Incident log (pack record list filtered to safety_incident)", "Incident detail (pack record detail)"]
components: []
---

# SAF-11 - Incident and near-miss log (minimum)

## Requirement

Full source row text (verbatim):

| SAF-11 | **Incident and near-miss log (minimum).** A record with: type (injury or illness, near-miss, property damage, unsafe condition, unexpected energization or start-up, unauthorized permit-space entry, other; admin-extendable), occurred-at and recorded-at (WOM-42), site, asset or location, linked work orders, people involved (by role or name, access limited by SAF-65), what happened, immediate action, severity (admin list). It feeds the safety events on the leadership page (RPT-20) and replaces the stopgap in DR3. Extension point: WRQ-09, RPT-20, PLT-22. | Should (Pack-1) | PR01 R-06; DEC DR3; REG [V] 1910.147(c)(4)(i) Note item (8); 1910.146(d)(13); 1910.178(l)(4)(ii)(B); SME:WF | The log is not an injury recordkeeping or reporting form (section 11) |

## Grounding

Tag: PARTIAL (G5). REUSE: the pack record registry (type with `fields_schema`, `status_list`, closing flag, `regulated`, retention, `pack_code`), `text` fields with `max_length`, addenda, hold, export. NET-NEW: field kinds `datetime` (S5a) and `list` (admin config list, additive, required by S21), links to work orders and permits (`pack_record_link`, S5b), role template grants (S22), the manifest path (S1), the leadership tile (S25).

Evidence (G5; paths relative to C:\REPOS\Wrenchwell_run12):
- A fixture type `test_pack_safety_incident` exists only in tests (`backend/tests/Wrenchwell.Tests.Integration/Run9/R2PackSupport.cs:46-47,170`); no product type: not found by `incident`, `near_miss` in `backend/src`, `frontend/src`, seed.
- Registration shape: `RegisterRecordTypesAsync` (`backend/src/Wrenchwell.Data/Setup/SystemSeeder.RecordTypes.cs:35-52`); pack types via `SystemSeeder.Packs.cs:23,57-`; `choice` values are inside the platform definition and not admin-editable (G5 SAF-11 evidence), while `app.config_list_value` is admin-managed (`PackContentMaterializer.cs:80-82`).
- Pack records have `created_at` only; occurred-at needs a datetime (`PackRecordSupport.cs:234`, only `date`).
- No work order link on a pack record (`M089_PackRecords.sql:36-55`).
- A technician can only create a Request (`TenantProvisioning.cs:57-60`), not a pack record.
- The stopgap is a code-held live list `safety_flagged_open` titled "Safety pack incident log not set up" (`DashboardService.cs:50,75-79`).

SAF findings (G5 SAF-11 section 4, plus this writer):
- SAF-11a: "feeds RPT-20 and replaces the stopgap in DR3": the stopgap is code; a pack can replace it only through the S25 tile registry (SAF-70).
- SAF-11b: "occurred-at and recorded-at (WOM-42)": WOM-42 is work order lifecycle timestamps; recorded-at is `created_at` (server), occurred-at is the new datetime field.
- SAF-11c: "admin-extendable" lists are impossible with `choice` as built; resolved by field kind `list` over `app.config_list_value`. The manifest also needs a key to seed the starting values (`config_lists`, one additive key beyond the S1 list, disclosed in the spec).
- SAF-11d (writer): a leader who cannot view the type cannot see incident counts (SAF-65 hides counts); see SAF-70 for the fallback.

## Design

- Record type `safety_incident` (family `safety_incidents`): regulated true (closed incident takes addenda only, SAF-66), statuses `open`, `investigating`, `closed` (closing); signature level simple for the approval slot (SAF-66); retention source "none stated" (SAF-68), keep by default.
- Fields (layout version 1): `incident_type` list (config list `safety_incident_type`, required), `severity` list (config list `safety_incident_severity`, required at close), `occurred_at` datetime (required; stored UTC, shown in the site time zone), `what_happened` text max 2000, `immediate_action` text max 1000, `people_involved` text max 500 (by role or name), `investigator` user_ref (SAF-66), `findings` text max 4000 (SAF-66). Layout attribute `detail_only: true` on the four text fields so lists, notifications and list exports omit them (SAF-65). No medical, diagnosis or injury-description field is defined (SAF-65: not asked by default; a structural test pins this).
- Lists: manifest key `config_lists` seeds `safety_incident_type` with the F1 starting values (injury_or_illness, near_miss, property_damage, unsafe_condition, unexpected_energization, unauthorized_permit_space_entry, other) and `safety_incident_severity` with `minor`, `moderate`, `serious` as structure, marked "starter, review by your safety person"; an Administrator adds or deactivates values through the existing config list screen (`configuration.edit`). A deactivated value stays valid and readable on records that hold it; a new record must use an active value.
- Columns used: `site_id`, `asset_id`, `location_node_id` of `app.pack_record`; recorded-at is `created_at`. Work orders and permits are `pack_record_link` rows (R1 route and constants; `records.packlink.added` or R1's name).
- Create right: `pack_records.create` at the site through the Safety Coordinator or Supervisor template or, for a Technician, an incident-report template granted to a person (Addendum S22: conservative; the grant is the area verb, so it also lets that person create other pack record types at their sites, recorded as an RS roles note). The field path for everyone else is the request link (SAF-67).
- Notification (S26, manifest type `safety_incident_reported`): sent to the Safety Coordinator role and the site supervisors who pass the visibility rule; the payload carries record id, type label, site and severity label only, never free text.
- Endpoints (existing, area `pack_records`): `POST /pack-records` (create, `RequiresOperationId`), `GET /pack-records?type=safety_incident` (view), `GET /pack-records/{id}` (view), `PATCH`, `POST .../status`, `POST .../addenda`.
- Audit events (existing, same transaction): `records.packrecord.created`, `.updated`, `.status_changed`, `.closed`, `records.packaddendum.added`; view audit is SAF-65.
- Leadership page: the manifest tile `incidents_open` (SAF-70) replaces the stopgap for users who can view the type.
- Screens: Incident log and Incident detail are the generic Pack record list and detail with a menu alias; no new screen.
- Protected attributes: none. Person only (S27).
- RS: isolation (RLS, pack-switch gate), audit, retention (keep default), roles (create right through a template), privacy (SAF-65).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the log is not an injury recordkeeping form; the record says so on screen and never asks for medical detail by default.
- Raymond Guidry [SME]: leadership wants the count; privacy decides who may see it (SAF-70 keeps the stopgap for everyone else).

## Acceptance

### SAF-11-AC1: A record holds the F1 fields

- **Given** Alpha with `safety_incidents` on from 2027-01-04, user Dana Ortiz (`pack_records.create` at Plant 2, America/New_York), asset "Press 4" and work order WO-1042
- **When** Dana creates a `safety_incident` on 2027-05-13 at 10:05 local with incident_type `unexpected_energization`, occurred_at 2027-05-12 21:40 local, severity `serious`, what_happened "Press cycled during die change", immediate_action "Press isolated, area cleared", people_involved "Die setter (A shift)", asset Press 4, and links WO-1042
- **Then** the record is `open` with occurred_at 2027-05-13T01:40Z, recorded_at (`created_at`) 2027-05-13T14:05Z, site Plant 2, asset Press 4, one work order link, and the audit has `records.packrecord.created`

### SAF-11-AC2: Admin-extendable lists and the length cap (negative)

- **Given** Administrator Alex Chen adds type "Chemical release" (code `chemical_release`) on 2027-05-14 and deactivates "other" on 2027-06-01
- **When** Dana creates an incident with type `chemical_release`, then one with `other` after 2027-06-01, then one with what_happened of 2001 characters, and reads the older record that holds `other`
- **Then** the first is accepted (201); the second is 422 `fields_invalid` "incident_type must be one of the active values"; the third is 422 `fields_invalid` "what_happened allows up to 2000 characters"; the older record still shows `other`

### SAF-11-AC3: Replaces the stopgap for people who may view it

- **Given** the Plant 2 incident of AC1 (status `open`), Dana (Safety Coordinator) and Operations Leader Raymond Pruitt who holds no view of the type
- **When** each opens the leadership page on 2027-05-14
- **Then** Dana sees the tile "Open incidents" with 1; Raymond sees the stopgap tile "Safety concerns open" (requests flagged safety concern) and no incident count; the stopgap title "Safety pack incident log not set up" is not shown to Dana

### SAF-11-AC4: Tenant isolation with negative control

- **Given** the incident of AC1, an Administrator of Bravo with no `safety_incidents` switched on, and an Alpha user whose sites exclude Plant 2
- **When** each calls `GET /pack-records/{id}`, `GET /pack-records?type=safety_incident` and `POST /pack-records` with the type
- **Then** the id and create answer 404 with the same body as an unknown id and the list shows no row and no count; NC1 Dana reads the record (200), NC2 Dana creates a record (201)

### SAF-11-AC5: Audit in the same transaction and idempotent create

- **Given** a create with `X-Client-Operation-Id` 0192f0aa-0011-7000-8000-000000000011 and a forced audit failure case
- **When** the request is sent twice, and the failing case is run
- **Then** one incident and one `records.packrecord.created` row exist (second call returns the same record, 200); in the failing case no `app.pack_record` row exists

### SAF-11-AC6: No medical field and person-only create

- **Given** the shipped layout and an AI actor and a rule actor
- **When** a structural test lists the field codes, and each non-person actor tries to create an incident
- **Then** no field code contains `medical`, `diagnosis` or `injury_detail`; each create answers 403 `human_only` and writes an audit row with the actor kind

## Out of scope here

Injury and illness recordkeeping or reporting forms to a government agency (F1 section 11). The anonymous report (not allowed, SAF-67).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Incident visibility per F907 (Safety Coordinator template and baseline Supervisor, site-scoped, owner visible); seals on close (F910); a probed incident id writes the same access-denied row as a random id (F963).
