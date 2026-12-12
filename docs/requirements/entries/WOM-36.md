---
id: WOM-36
title: "Technician my day, work order and sync center screens offline (WOM-36 offline use)"
module: "Work orders (WOM) - mobile"
priority: Must
phase: run8
slice: "WS-C"
status: Resolved
source: "Business_Requirements/cmms-business-requirements.md line 109 (WOM-36); Addendum M13; grounding section 5 (GET /scheduling/my-day, /work/my REUSE); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "WOM-36 (Module A). 1a is online with save state and draft kept. This entry is 1b offline: view assigned work, change status, see sync state."
decisions: ["Addendum D9", "Addendum D38", "R8-28"]
owner-overlap: "MOB-07, MOB-06, MR8-18 notices, MR8-18, MOB-04"
screens: ["scr-mob-myday", "scr-mob-wo-detail", "scr-mob-sync", "scr-mob-asset", "scr-mob-wo-list", "scr-mob-wo-status"]
components: ["src/screens my day", "work order detail", "status change", "sync center"]
---

# WOM-36 - Technician my day, work order and sync center screens offline (WOM-36 offline use)

## Requirement

Full source text (WOM-36, cmms-business-requirements.md line 109): "Technicians can view assigned work, change status, log time, take photos, add notes, scan parts and complete work offline. Sync is automatic, sync state is visible, and no entry is lost. Conflicts are surfaced, and rules are set in the architecture. **Phase 1b** (DR1: the first release is web-first with no offline). **1a behavior:** online web entry with visible save state, and a draft kept in the browser if the connection drops; whether an installable web app with limited offline is in 1a is a pending ruling (PR03 1.1). "No entry is lost" is testable as: an entry stays on the device until the server confirms it, and an entry rejected at sync is shown to the user and never discarded silently; the sync window and entry targets are to be set with a practitioner (PR03 8.6)."

REUSE the routes `GET /scheduling/my-day`, `GET /work/my`, `POST /work-orders/{id}/transitions` (complete is refused 409 `use_closeout`, so completion goes through closeout, MOB-24-R8). NET-NEW screens read ONLY from the local store: my day lists the technician's downloaded work orders sorted by scheduled time with priority text, asset and location, downloaded-through time and the sync indicator; the work order screen shows status, asset history, steps, parts, notes and an action bar with 48 px targets; a status change offline is queued ("Saved on this device") and only permitted transitions are offered. The sync center lists every queued, needs-attention, rejected, conflict and held item with its state in text and its age. Technician views are single column and work at 320 px with no two-dimensional scrolling. Ruling R8-28: the sync window and entry-count targets of WOM-36 (to be set with a practitioner) are the numbers of R8-04; no other target is invented.

Screens: scr-mob-myday, scr-mob-wo-detail, scr-mob-sync, scr-mob-asset, scr-mob-wo-list, scr-mob-wo-status. Round R3, workstream C.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: my day first, one tap into a job, status in words.
- Walter Fontaine [SME]: an entry rejected at sync must be shown, never silently discarded (WOM-36 testable line).

## Acceptance

### WOM-36-AC1: My day offline

- **Given** 11 downloaded work orders and the device offline
- **When** the technician opens my day
- **Then** all 11 are listed from the local store sorted by scheduled time with the downloaded-through time and the indicator "All sent"

### WOM-36-AC2: Status change queued

- **Given** a work order Planned and the device offline
- **When** the technician taps Start work
- **Then** the status shows In progress with "Saved on this device, not yet sent", the op is queued, and the transition list offers no "Complete" (closeout is the route)

### WOM-36-AC3: Sync center lists everything

- **Given** 2 waiting, 1 rejected with reason, 1 conflict, 1 held
- **When** the sync center is opened
- **Then** 5 rows each show a state word, the age and the record, and tapping a rejected row opens it for editing

### WOM-36-AC4: 320 px and targets

- **Given** a 320 px wide viewport
- **When** my day and the work order screen are rendered
- **Then** there is no horizontal scroll, body text is at least 16 px and every primary action is at least 48x48

## Out of scope here

Entry screens (MOB-04), closeout (MOB-24-R8).

## Test notes

RNTL: lists and states. e2e web (phone viewport, setOffline): my day and status.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Technician my day, work-order list and detail, status change and sync center over the local store: a status change queues a named transition op with "Saved on this device, not yet sent" and never offers Complete (closeout is the route); the A3 download plumbing (c3bc098) feeds the detail from the real sync feed.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close); c3bc098 (A3 feed). Tests: `mobile/src/screens-tests/wo-detail-list-status.test.tsx`, `my-day.test.tsx`, `my-day-offline.test.tsx`, `my-day-fix3.test.tsx`, `sync-ui.test.tsx`, `a3-screens.test.tsx`.
- **Amended or owed by ruling:** K8-38/K8-40: the transition op carries the transition code and rowVersion, not a target status; K8-69 (2): the status screen maps the server's transition codes to labels. scr-mob-asset is not built (no mobile asset screen; MOB-06 AC2 stays Open for the document viewer).
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Stays Open.
- WOM-36-AC1 (My day offline from the local store, sorted, downloaded-through time, "All sent"): PROVEN-LIVE - e2e-mobile/w4b-myday-strip.spec.ts "W4b-2 WOM-36-AC1" green in w4bdev/w4b-myday-strip_run2.log, _run3.log, w5bdev/regress-w4b.log. Disclosed: the sort key is the due date (K8-99; the test orders carry no scheduled start), not "scheduled time" as worded - for Scott's eye.
- WOM-36-AC2 (offline Start work -> In progress with "Saved on this device, not yet sent", op queued, no "Complete" offered): the queued offline Start work with "Saved on this device" is live in w4a-conflicts.spec.ts (W4a-1/W4a-2 setup; green w4adev/w4a-conflicts-1.log, -2.log, w5bdev/regress-w3w4a.log); NOT-PROVEN: the "In progress" display and the absence of "Complete" (no live spec asserts them; offline-entry.spec.ts has no run log).
- WOM-36-AC3 (sync center: 5 rows with state word, age and record; tapping a rejected row opens it for editing): editing PROVEN-LIVE - w4a-rejected.spec.ts "W4a-3" green in w4adev/w4a-rejected-1.log, -2.log, w5bdev/regress-w3w4a.log; NOT-PROVEN: the five-state listing with the age on each row (the audit found no age; no live spec).
- WOM-36-AC4 (320 px: no horizontal scroll, body text >= 16 px, primary actions >= 48x48): NOT-PROVEN - the live harness runs at 320 px wide (e2e-mobile/playwright.config.ts) but no live spec measures scroll width, font size or target size; my-day.spec.ts has no run log.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log.

- WOM-36-AC1: w4b-myday-strip.spec.ts "W4b-2 WOM-36-AC1: My day offline lists the downloaded orders by scheduled time with \"All sent\"" passed [44/96] and 2/2 in dev_scratch/k8127/mydaystrip1.log (sort by scheduled time then due, ruling K8-107 (3), built K8-114) - **verified live**.
- WOM-36-AC2: w6e1-sync-states.spec.ts E1-09 [73/96] (offline Start work -> In progress with "Saved on this device, not yet sent", queued, no "Complete"); offline-entry.spec.ts "an offline status change queues with \"Saved on this device, not yet sent\" and never offers Complete" [10/96] - **verified live**.
- WOM-36-AC3: w6e1-sync-states.spec.ts E1-09 [73/96] (5 rows each with a state word, the age and the order number; the held row's 403 is answered by the harness - the real 403 path is w1-refusal-routing [17/96]); tapping the rejected row opens it for editing: w4a-rejected.spec.ts W4a-3 [36/96] - **verified live**.
- WOM-36-AC4: w6e1-shell.spec.ts "E1-03 WOM-36-AC4: 320 px - My day and the work order: no horizontal scroll, body text >= 16 px, primary actions >= 48x48" passed [72/96]; my-day.spec.ts "... at 320 px with no horizontal scroll" [7/96] - **verified live**.
