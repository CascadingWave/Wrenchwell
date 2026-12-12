---
id: MOB-10
title: "Time integrity on the device: occurred-at, late-entry reason, device time and clock offset"
module: "Mobile and offline (MOB) - time"
priority: Must
phase: run8
slice: "WS-B"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 25 (MOB-10); Addendum 4.4, G3; grounding section 2 (late-entry REUSE); phase assignment tags MOB-10 1b; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-10 (Module E; the API side exists). Server header reading is MR8-06. Permit behaviour is MOB-05."
decisions: ["Addendum D25", "Addendum G3", "R8-23"]
owner-overlap: "MR8-06, MR8-02, WOM-36, MOB-04, PLT-53-R8"
screens: ["scr-mob-time", "scr-mob-checklist", "scr-mob-step"]
components: ["src/domain late-entry prompt", "clock offset tracker"]
---

# MOB-10 - Time integrity on the device: occurred-at, late-entry reason, device time and clock offset

## Requirement

Full source text (MOB-10, cmms-business-requirements-E-mobile-and-offline.md line 25): "**Time integrity (1a and 1b):** every field entry stores **occurred-at** (when the event happened, as entered or as captured by the device clock), **recorded-at** (server receipt time) and device time. An entry whose occurred-at is earlier than recorded-at by more than an admin-set threshold is marked a **late entry** and requires a **reason**; the flag is visible on the record and in reports. This covers a daily vehicle report written later from a dead zone and any entry made after the fact. For regulated records, recorded-at is the server time of record, and occurred-at is shown as entered, with who entered it. **Permit expiry:** what is enforced when the device is offline and what is only flagged at sync is stated per permit type; a permit that expires while offline is flagged at sync, and fail-closed versus stale-cache behavior is open (see the disagreement in Panel Review 03 section 4)"

REUSE: `time_entry` and other records already store occurred_at (user entered), recorded_at (server clock, never editable), late_entry and late_reason; `TimeEntryRules.IsLate` margin comes from rule `workorders.timestamps` and is served to the app by `GET /mobile/config` (REUSE+). NET-NEW in the app: occurred-at defaults to the device clock and is editable; client_time is the raw device clock at save; the offset header comes from the last `Date` header; the app asks for a late-entry reason while offline when occurred-at is older than the margin and the server re-decides at apply (422 `late_reason_required` becomes rejected, entry kept). Regulated records show "Time of record: server time" plus occurred-at as entered and who entered it. Display uses the site time zone; storage is UTC. Ruling R8-23: until the margin has been downloaded the app asks for a reason when occurred-at differs from the device clock by more than 5 minutes (more prompting, never less than the server needs).

Screens: scr-mob-time, scr-mob-checklist, scr-mob-step. Round R2, workstream B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the daily report written later from a dead zone must say so, with a reason, and the flag must show on the record.
- Rosalie Thibodeaux [SME]: the reason prompt must be one short field, not a form.

## Acceptance

### MOB-10-AC1: Late entry asks once

- **Given** a late margin of 60 minutes and a time entry whose occurred-at is 3 hours earlier
- **When** the technician saves offline
- **Then** a single reason field appears, the entry is saved with the reason, and after sync the record shows the Late flag and reason

### MOB-10-AC2: Device clock far off

- **Given** a device clock 3 days behind the server
- **When** an entry is saved and synced
- **Then** client_time keeps the device value, the offset header shows about -259200000 ms, recorded_at is server time, FIFO order follows seq not the clock, and no entry is refused for the clock

### MOB-10-AC3: Server re-decides (negative)

- **Given** an entry saved with no reason because the margin was unknown and 2 hours old
- **When** it is applied
- **Then** 422 late_reason_required marks it rejected, it stays editable, and entering a reason applies it exactly once

### MOB-10-AC4: Regulated record shows server time

- **Given** a regulated record entered offline at 10:15 and received at 16:40
- **When** it is opened
- **Then** it reads "Time of record 16:40 (server)" and "Occurred 10:15 as entered by <user>"

## Out of scope here

Permit-specific enforcement (MOB-05).

## Test notes

R2 note (Developer): needsLateReason (offline prompt rule, fail-toward-prompting default), clock-offset header, FIFO-by-seq and the server late path are built and tested (domain tests, F7, R1a context tests). OPEN for the capture-screen halves of AC1/AC4: the single reason field and the record's server-time display land with the entry screens (R3).

R5 grounding (Developer, 2026-11-13, head 413ba3c): STILL OPEN for the screen halves of AC1 and AC4. AC1: no screen shows a reason field - the R3 review fix (8072a7f, C3) attaches the standard reason "Recorded offline; synced when back in coverage" (mobile/src/ops/builders.ts OfflineLate) to every offline op, and scr-mob-time (app/wo/[id]/time.tsx) is a start/stop timer with no occurred-at edit; checklist-time.test.tsx only asserts a lateReason is present. This also departs from R8-23 (the app asks the user for a reason) and needs a ruling or the field. AC4: no screen renders "Time of record ... (server)" or "Occurred ... as entered by"; grep of mobile/src finds neither. Missing: the single reason field on the capture screens, the regulated-record time display, and their RNTL tests.

unit (mobile): margin logic, offset. integration: late reason at apply (REUSE). RNTL: prompt.

## Resolution (Run 8 R5b, 2026-11-13)

- **Built:** AC1: "Add time by hand" on scr-mob-time asks once for a reason when the start is outside the downloaded late margin (5-minute fallback until the margin is downloaded, R8-23), refuses to save without one, and sends the person's own reason; the margin comes from GET /mobile/config and survives an offline restart. AC4: the work order detail carries its time entries with the server recorded time and the enterer's name (name only), and the screen shows "Time of record HH:MM (server)" and "Occurred HH:MM as entered by <name>" in the site time zone.
- **Evidence:** r5b-time.test.tsx (6), r5b-record-times.test.tsx (3), r5b-detail-feed.test.tsx (5), R5bDetailFeedTests (6). Register K8-78, K8-79 (2): stopping a live timer is not a late entry and keeps its behaviour.
- **Amended or owed by ruling:** K8-79 (1): hand entry uses typed date-time fields, not a picker. AC2 (device clock far off) and AC3 were built in R2/R3 as recorded above.
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright runs are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC1 PROVEN-LIVE (w5b-late-report.spec.ts W5b-5b: "Late entry" asks once, saved offline, the server stores late + reason, the phone then shows "Late" and the reason - w5bdev/final-B.run1.log, final-B.run2.log); AC3 PROVEN-LIVE (w4a-rejected.spec.ts W4a-3: 422 -> rejected, editable, sent again, applied once - w4adev/w4a-rejected-1.log, -2.log; the 744-hour cap stands in for late_reason_required, which the device cannot reach, K8-96 (5)).
- NOT-PROVEN AC2: no live spec runs with a device clock 3 days off (client_time, offset header, recorded_at, FIFO by seq); Jest and backend only, and a browser can set its clock.
- NOT-PROVEN AC4: no live spec asserts "Time of record <hh:mm> (server)" and "Occurred <hh:mm> as entered by <user>" on a record (server half R5bDetailFeedTests MOB-10-AC4 only).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Owner's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log.

- MOB-10-AC1: w5b-late-report.spec.ts "W5b-5b MOB-10-AC1: a late time entry saved offline reaches the server late with its reason, and the phone then shows \"Late\" and the reason" passed [53/96] - **verified live**.
- MOB-10-AC2: w6e1-time.spec.ts "E1-15 MOB-10-AC2: a device clock 3 days behind - client time kept, offset sent, server time recorded, FIFO, nothing refused" passed [76/96] (offset sign = server minus device, ruling K8-112 (1)) - **verified live**.
- MOB-10-AC3: w4a-rejected.spec.ts W4a-3 passed [36/96] (422 -> rejected, editable, sent again, applied once; the 744-hour cap stands in, K8-96 (5)) - **verified live**.
- MOB-10-AC4: w6e1-time.spec.ts "E1-14 MOB-04-AC2 + MOB-10-AC4: ... a late hand entry shows \"Time of record\" and \"Occurred ... as entered by\"" passed [75/96] - **verified live**.
