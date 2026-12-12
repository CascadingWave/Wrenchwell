---
id: FLT-26
title: "Late entry: occurred-at, recorded-at, late flag and reason on the DVIR"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-26 (F4-D); grounding G2 (FLT-26); section 7 item 9"
tag: PARTIAL
decisions: ["FLD1", "Addendum FL9", "Addendum FL24", "Addendum FL23"]
owner-overlap: "FLT-23, FLT-30 (late report still open for the hold), FLT-60 (offline server half, R5), WOM-42, MOB-10, PLT-53, PLT-27 (notices)"
screens: []
components: []
---

# FLT-26 - Late entry

## Requirement

**Late entry (the dead-zone yard).** Every DVIR stores occurred-at (when the check or defect happened, entered or defaulted to now), recorded-at (server time, never editable) and the entering user. When occurred-at is earlier than recorded-at by more than the admin-set margin, the report is flagged **late entry** and a reason is required; the flag is on the record, on the vehicle file packet and in reports. In 1a the app is online only, so this covers a driver who writes the report after returning to coverage; 1b adds a device-time queue (FLT-60). A late report whose occurred-at is before the vehicle's next use is still treated as open for the hold (FLT-30), and the supervisor is notified that the vehicle may have run before the report arrived. Extension point: WOM-42, MOB-10, PLT-53. **Acceptance:** Given a driver submits at 18:40 a report with occurred-at 14:10 and the margin is 60 minutes, when saved, then it is flagged late, the reason box is required, and both times show on the record.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(1) (report at the completion of each day's work); CORE WOM-42, MOB-10, PLT-53; PR03 1.4; SME:TB, WF

Open question (F4 file): Margin value and acceptable delay: practitioner and counsel

## Grounding

Tag: PARTIAL. REUSE: the margin, late flag and reason pattern of pre-use and the Run 8 work. NET-NEW: occurred-at and a late flag on pack records, a per-layout margin, the supervisor notice, the "ran before the report" flag.

- Pre-use stores `occurred_at`, `late_entry`, `late_reason` (`M209_PreuseLateEntry.sql`; `InspectionService.cs:780`; check `:1017-1019`: "This time is more than {margin} minutes ago. Say why it is entered late."); future tolerance 2 minutes (`:49`).
- The margin is one org-wide key: `workorders.late_margin_minutes`, default 15 (`system-seed.json:606-607`; `RuleLookup.cs:75`), shared by every work record.
- `pack_record` has no occurred-at or late column (M089:36-55); `created_at` is the database clock (recorded-at); entries carry `occurred_at` and `recorded_at` (M113). Safety incident stores `occurred_at` as a layout field (`PackIncidents.cs:48`).
- Run 8 queue: `preuse_submit` only; the queue auto-fills a reason (`mobile/src/ops/builders.ts:47,50`).
- Notices: manifest `notification_types` (`PackNotificationTypes.cs:15`), `INotifier`.

Findings:
- F4-FLT-26-a: "1b adds the device-time queue": the native app is already in main with a pre-use queue; a pack-record queue builder does not exist, so the offline path is real work (FLT-60, R5, server half and web late entry only, FL24).
- F4-FLT-26-b: "admin-set margin" per pack exists only as the shared org key; a 60-minute DVIR margin would change work orders unless a Fleet key is used (`system-seed.json:606-607`).
- F4-FLT-26-c: "a report at 18:40 for 14:10" works for pre-use only on the same day; a report whose day is not today is refused (`InspectionService.cs:760`, `:1013`). The DVIR does not reuse that coupling.

## Design

- Additive columns on `app.pack_record` (new migration, number assigned at build): `occurred_at timestamptz null`, `late_entry boolean not null default false`, `late_reason text null`; the layout declares `occurrence: { field: "occurred_at", late_margin_minutes: 60, future_tolerance_minutes: 2, reason_field: "late_reason" }` (pack data). Generic: any layout with an `occurrence` block gets the computation; no Fleet branch in core. `recorded_at` is `created_at` (database clock, never an input).
- Margin resolution: site setting `fleet.dvir.late_margin_minutes` (table `pack_site_setting`, FLT-25 approval path) over the layout default 60; the shared key `workorders.late_margin_minutes` is never read or changed. The 60 is a working default (practitioner and counsel owed, F4 section 7 item 9).
- Computation in `FleetDvirTypeRules.PrepareAsync`: occurred_at defaults to now; occurred_at later than recorded_at by more than the future tolerance is refused 422 `fleet_dvir_future_time`; `recorded_at - occurred_at` greater than the margin sets `late_entry = true` and requires a `late_reason` of 3 to 500 characters, else 422 `fleet_dvir_late_reason_required`. Reports for an earlier day are allowed (no PM-cycle coupling). Both times show on the record and the driver screen.
- Ran-before-report: "next use" is the first recorded activity on the vehicle after occurred_at: a later `fleet_dvir` record of the vehicle, a driver review entry, a meter reading, or a custody check-out. When one exists at save, layout field `used_before_report` is stored true, the report still places its holds (open for the hold, FLT-30), and the shop lead and the fleet manager are notified through `notification_types` item `fleet_dvir_late_after_use` (in-app, email, push as built; never SMS). The notification handler honours `audience_role` (FL23, R5 glue; until it lands the service sends to the site's holders of the certifier permission by user id).
- Audit (same transaction): `fleet.dvir.late_entered` (occurred_at, recorded_at, margin, reason) and `fleet.dvir.late_after_use_flagged` (first later activity kind and time). The late flag is part of the layout view, reports and the vehicle packet (FLT-50, R4). RS: audit (times are evidence; recorded_at never editable), isolation.
- Offline: out of range here (FLT-60). When the client queue lands, it sends the device time as occurred_at with its client operation id; the queue must show the reason box (it must not auto-fill the reason for this builder; owed to the client half).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: a one-line reason, not a lecture; the yard has no signal and the report is written in the office an hour later [INF].
- Walter Fontaine [SME]: both times and the entering user are the evidence; recorded-at must be the server's clock or the flag means nothing [INF].

## Acceptance

### FLT-26-AC1: 18:40 report for 14:10 is flagged late with a required reason (source acceptance)
- **Given** margin 60 minutes at Depot North (America/Chicago), tractor T-114, driver Jamal Reyes
- **When** on 2027-03-08 at 18:40 (00:40 UTC on 2027-03-09) Jamal posts a defect report with occurred_at 14:10 and no reason, then again with reason "No signal at the north yard; written in the office"
- **Then** the first post is refused 422 `fleet_dvir_late_reason_required` and writes nothing, the second is saved with `late_entry` true, occurred_at 14:10 and recorded_at 18:40 shown on the record, and `fleet.dvir.late_entered` is audited in the same transaction

### FLT-26-AC2: boundary at the margin
- **Given** margin 60 minutes
- **When** a report with occurred_at 17:40 is saved at 18:40, and another with occurred_at 17:39 is saved at 18:40
- **Then** the first is not late (exactly 60 is not more than the margin) and needs no reason, the second is late and needs one

### FLT-26-AC3: future time and the server clock (negative)
- **Given** the server time 18:40
- **When** a driver posts occurred_at 18:50, and posts a body that tries to set `recorded_at`
- **Then** the first is refused 422 `fleet_dvir_future_time`, the body field `recorded_at` is ignored or refused 422 and the stored recorded_at is the server time

### FLT-26-AC4: report for an earlier day and run before the report
- **Given** T-114 has a meter reading entered at 16:05 on 2027-03-08 by Jamal
- **When** on 2027-03-09 at 07:30 Jamal files a defect report with occurred_at 2027-03-08 14:10 and a late reason
- **Then** it is accepted (earlier day allowed), `used_before_report` is true, the hold is still placed, the shop lead Sofia Lindqvist and the fleet manager Harriet Boyd are notified "vehicle may have run before the report arrived", and `fleet.dvir.late_after_use_flagged` names the meter reading at 16:05

### FLT-26-AC5: margin is the Fleet key, not the work-order key
- **Given** `workorders.late_margin_minutes` 15 and the Fleet margin 60
- **When** a work order is entered 30 minutes late and a DVIR is entered 30 minutes late
- **Then** the work order is flagged late, the DVIR is not; changing the Fleet margin through the approved setting changes no work-order behaviour

### FLT-26-AC6: isolation with negative control
- **Given** Alpha's late report and a user of organization Bravo, and an Alpha user whose sites exclude Depot North
- **When** each calls the report list filtered `late_entry = true`
- **Then** neither sees the row (empty list; direct read answers 404 with the unknown-id body); negative control NC1 (Alpha shop lead at Depot North sees it) and NC2 (the same user filters by `late_entry` and gets the one row)

## Deferred

- The device-time queue and the client reason box: the client half is a later run; the server accepts a client-supplied occurred_at today (FLT-60 server half in R5). Real-device behaviour is an owed human check.
