---
id: FLT-33
title: "More than one vehicle in a day: my reports today and another vehicle prompt"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-33 (F4-D); grounding G2 (FLT-33)"
tag: PARTIAL
decisions: ["FLD7", "Addendum FL8", "Addendum FL9"]
owner-overlap: "FLT-23, FLT-24, PLT-53 (my day), PLT-53-R8 (operator day list)"
screens: ["My reports today (new thin driver screen)"]
components: []
---

# FLT-33 - More than one vehicle in a day

## Requirement

**More than one vehicle in a day.** A driver who operates a second vehicle starts a second report; the app shows the driver's reports for the day and prompts "another vehicle?" at the end of a report. Extension point: PLT-53.

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.11(a)(2)(i); SME:TB (edge case)

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: one pack record per asset, so two vehicles are two records; the pre-use "my day" idea. NET-NEW: the "my reports today" read for a driver without `pack_records.view`, the prompt.

- Pre-use is one submission per PM cycle and asset-day (`uq_inspection_preuse_check_cycle`, `InspectionService.cs:797-800`, M047:43); the device list `DevicePreuseAsync` (`InspectionEndpoints.cs:45`, `mobile/src/app/my-day.tsx`) shows the operator's day for pre-use only.
- Pack record list filters are type, status, site, text and one field and value (`PackRecordEndpoints.cs:28-33`); no creator or date filter (not found by `created_by` in `PackRecordService.ListAsync`); the Operator holds no `pack_records.view` (`TenantProvisioning.cs:76-78`).
- Local-day bounds in pre-use use the site's time zone (`InspectionService.cs:1013`, "start of the cycle's local day"); the DVIR day read reuses the same helper (verify at build).

Findings:
- F4-FLT-33-a: "extension point PLT-53": PLT-53-R8 "my day" lists the operator's pre-use and requests only; a DVIR list is new work, not a flag.
- F4-FLT-33-b: pre-use refuses a second submission per use day per PM and asset; the DVIR has no such rule, so one driver can file several reports for one vehicle in a day (allowed; each is a separate regulated record).

## Design

- Route `GET /fleet/dvir/mine?siteId=&date=` (permission `checklists.execute`): returns the caller's own reports whose `occurred_at` falls on the site-local day (the day is computed in the site's time zone; `date` defaults to the current local day); fields: report id, vehicle name, occurred_at, recorded_at, check kind, defect count, holds active count, late flag. A read over `pack_record` by `created_by` = caller and `occurred_at` range; it never returns another driver's report; the Operator needs no `pack_records.view`. Optional paging (page size 50).
- Front end only: after a signed report the screen shows "Report saved" with "Another vehicle?" (primary: scan next vehicle; secondary: "I'm done") and the list of today's reports. The prompt is not stored.
- No uniqueness rule across vehicles or days; two reports for one vehicle in a day are allowed; the second does not change the first.
- No new table; one index on `pack_record (org_id, created_by, occurred_at)` (new migration, additive, number assigned at build) so the day read does not scan.
- Audit: reads write no audit row; creation events are FLT-23. RS: isolation (own rows only; site and organization scoped), roles (no verb added).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a driver who runs a second truck in one shift and finds a defect on it must be able to file it without fighting the app [INF].
- Rosalie Thibodeaux [SME]: the "another vehicle?" prompt must be one tap away from the scan, and "I'm done" must be as easy [INF].

## Acceptance

### FLT-33-AC1: second report for a second vehicle, list for the day (source acceptance)
- **Given** driver Jamal Reyes signed one report for tractor T-114 on 2027-03-08 at 12:10 America/Chicago and starts a second vehicle, tractor T-120
- **When** Jamal posts a report for T-120 at 18:20 and opens `GET /fleet/dvir/mine?date=2027-03-08`
- **Then** two reports are listed (T-114 at 12:10, T-120 at 18:20) with their holds count, and the response to the second post carries `nextAction = "another_vehicle_prompt"` for the screen

### FLT-33-AC2: local day boundary
- **Given** a report with occurred_at 2027-03-08 23:50 America/Chicago (05:50 UTC on 2027-03-09) and another at 00:10 on 2027-03-09 local
- **When** Jamal lists `date=2027-03-08`
- **Then** only the 23:50 report appears (the day is the site's local day, not UTC)

### FLT-33-AC3: a driver sees only their own reports (negative)
- **Given** Amara Okafor's report on 2027-03-08
- **When** Jamal lists the same day and reads Amara's report id through `GET /fleet/dvir/{id}`
- **Then** the list has no row of Amara; the direct read is allowed only as "the vehicle's last report" through the start route, not as a driver's own list, and a request for another driver's list by user id is refused 422 (no user parameter exists)

### FLT-33-AC4: isolation with negative control
- **Given** Alpha reports and a badge driver of organization Bravo, and an Alpha driver whose site is Depot South
- **When** each lists the day for Depot North
- **Then** both get 404 for the site id (the unknown-site body) and no rows; negative control NC1 (Jamal lists Depot North, 2 rows) and NC2 (Jamal lists with the default date and gets the same two rows)

### FLT-33-AC5: same vehicle twice in a day is allowed
- **Given** Jamal's report for T-114 at 12:10
- **When** he posts another report for T-114 at 17:30 with a defect
- **Then** both records exist, the second places its hold, the first is unchanged, and no 409 appears

### FLT-33-AC6: no audit noise, reads are scoped
- **Given** any list call
- **When** it runs
- **Then** no `fleet.*` event is written, and a structural test finds the new index `(org_id, created_by, occurred_at)` in the schema; the list is capped at 50 rows per page
