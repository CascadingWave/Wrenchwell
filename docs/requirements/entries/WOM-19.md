---
id: WOM-19
title: "Downtime captured separately from labor, one record per interval"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-19; cmms-business-requirements.md line 76; Architecture Addendum v1 D14; round R5"
parent: "Row: 'Downtime is captured separately from labor ... one downtime record per interval, each with a source (manual entry, out-of-service WOM-47, import); overlapping sources on the same asset merge into the one record, so an interval is never counted twice.'"
decisions: ["D14", "Q7", "PR03 4.1"]
owner-overlap: "WOM-19 owns the entry of downtime from a work order and the failure-occurred-at field; the asset status service owns the single record; WOM-47 is the other writer"
screens: ["scr-wom-execute", "scr-wom-detail", "scr-wom-closeout"]
components: []
---

# WOM-19 - Downtime and failure-occurred-at

## Requirement

Source row text (grounding_B1.md, WOM-19): "Downtime is captured separately from labor: asset down yes or no, start, end, reason from a list. A separate failure-occurred-at field records when the failure happened or was found (it may be unknown and is then flagged), distinct from downtime start; MTBF (RPT-10) uses it. There is one downtime record per interval, each with a source (manual entry, out-of-service WOM-47, import); overlapping sources on the same asset merge into the one record, so an interval is never counted twice." Priority Must, phase 1a, evidence CMP 4/4; SME:AR; PR03 4.1; decisions Q7, WOM-47 single record rule.

Decision (Addendum D14, single source of truth): a downtime entry made on a work order writes an `asset_status_event` row with source = work_order and the order id. There is no second downtime table. The order screen shows the merged view read from `asset_status_event`.

Reuse status: REUSE `Modules.Assets/AssetService.Status.cs` (downtime is derived from out-of-service and return events and never typed, lines 12-14; table `app.asset_status_event` with From/ToStatus, ReasonValueId, EffectiveAt, BackdateReason, SupersedesEventId, SignoffRef) and `DowntimeRateService` in Modules.Catalog. EXTEND: a `source` value and a work order reference on the event, plus a downtime reason list as a config list (REUSE `app.config_list`, kind reason; seed NET-NEW). NET-NEW: the failure_occurred_at field (on the per-asset line, with an unknown flag) and the merge rule.

Screens: entry on scr-wom-execute and scr-wom-closeout, review on scr-wom-detail. Permission area: work_orders (execute for the technician, edit for the office) plus assets status permission as enforced by the existing asset status path.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: MTBF uses failure-occurred-at, not downtime start; a night-shift failure found next morning is 'unknown, flagged', never blank [V grounding_B1 WOM-19].
- Raymond Guidry [SME]: double counting an hour inflates the downtime cost he must defend [V grounding_B1].
- Rosalie Thibodeaux [INF]: down yes or no must be one tap with the time defaulting to now and editable.
- Walter Fontaine [INF]: backdated downtime keeps a backdate reason (the existing BackdateReason column) and both occurred-at and recorded-at.
- Terrence Boudreaux [INF]: where the manual interval overlaps an out-of-service interval, the merged record keeps both sources visible in its history.

## Acceptance

### WOM-19-AC1: Manual downtime writes the single record

- **Given** an asset line on an In progress order
- **When** the technician records down yes, start, end and a reason from the list
- **Then** one `asset_status_event` interval with source work_order and the order id exists, no separate downtime table row is created, and one audit event workorders.downtime.recorded is written

### WOM-19-AC2: Overlap merges (SME edge)

- **Given** an out-of-service interval already exists for the asset from WOM-47
- **When** a manual entry overlaps it
- **Then** they merge into one record covering the union, the history lists both sources, and the total counted downtime for the interval is unchanged

### WOM-19-AC3: Failure time unknown

- **Given** a failure found next morning
- **When** the technician leaves failure-occurred-at empty and saves
- **Then** it is stored as 'unknown' with a flag (not null), and the MTBF input excludes the unknown value and counts it as flagged

### WOM-19-AC4: Permission and tenant isolation (negative)

- **Given** a Read-only/Auditor, a user without work_orders.edit, and a user of organization B
- **When** each tries to record downtime or read the order downtime by id
- **Then** the first two are refused (403, disabled with reason), organization B gets 404, and nothing is written to `asset_status_event`

### WOM-19-AC5: Phone, 320 px

- **Given** a technician on a 320 px screen
- **When** they tap 'Asset is down', accept the default start of now, pick a reason and save
- **Then** the entry takes no more than four taps, the control is at least 44 px, and a failed save shows 'Not saved' with Retry and creates one interval after a retry

## Out of scope here

Downtime cost computation beyond the existing rate (reporting), MTBF report itself (RPT-10), import source (WOM-44 only stores the source value).

## Open questions

- Which side wins the reason when two sources overlap with different reasons; lean: keep the earliest-written reason and list the other in history.

## Test notes

backend: merge rule on overlapping intervals, unknown flag. api: 403/404. isolation: event rows remain tenant-isolated (existing table). e2e (@phone): record downtime in four taps.
