---
id: MOB-04
title: "Technician offline set: checklists, time, readings, notes and parts issue"
module: "Mobile and offline (MOB) - technician flows"
priority: Must
phase: run8
slice: "WS-C"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 19 (MOB-04); Addendum M14; grounding section 5 (execution routes, REUSE); Business_Requirements MOB-04; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-04 (Module E). 1a online with a drop banner. Create request or work order is MR8-19; closeout MOB-24-R8; signature MOB-18; photos MOB-11; scan MOB-12."
decisions: ["Addendum D9", "Addendum D25", "R8-29"]
owner-overlap: "MR8-10 (client ids), MOB-17 (validation), MOB-10 (late reason), MOB-07"
screens: ["scr-mob-checklist", "scr-mob-time", "scr-mob-readings", "scr-mob-notes", "scr-mob-parts", "scr-mob-part-issue", "scr-mob-step"]
components: ["checklist runner", "time logging", "readings entry", "notes", "parts issue"]
---

# MOB-04 - Technician offline set: checklists, time, readings, notes and parts issue

## Requirement

Full source text (MOB-04, cmms-business-requirements-E-mobile-and-offline.md line 19): "Offline, a technician can: view assigned work and asset history; run checklists; log time; take photos; add notes; record readings; scan and issue parts; sign; complete work; create a request or work order. **1a behavior (online only):** the same functions work in the browser while connected; if the connection drops, the screen says so, does not discard what the user has entered on the open screen, and a save that failed is shown as failed, never as saved"

REUSE the routes: `PUT /work-orders/{id}/steps/{stepId}` (RecordStepRequest with rowVersion), `POST .../time/start`, `.../time/{entryId}/stop`, `.../time`, `POST /meters/{id}/readings` and batch, `POST /work-orders/{id}/comments`, part lines and `issue|return|not-used` (require `X-Client-Operation-Id`). The app queues each as an op with its own client id (MR8-10) and op id. Checklist runner handles up to 300 steps with result, value or choice, note and skip reason; a timer started offline stops offline and the server applies `workorders.timer_max_hours` and flags at sync; notes up to the server limit with a counter; parts issue by scan or search offline decrements the LOCAL view only and is applied once by op id; a shortfall at apply (not enough in the bin) comes back rejected with the reason and is never reversed automatically (Gwendolyn lens). Ruling R8-29: stock levels on the device are labelled "as of <time>" and are advisory.

Screens: scr-mob-checklist, scr-mob-time, scr-mob-readings, scr-mob-notes, scr-mob-parts, scr-mob-part-issue, scr-mob-step. Round R3, workstream C.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: run the whole job without signal and have it all arrive.
- Gwendolyn Hebert [SME]: scan-to-issue offline must never double-issue; a shortfall shows, it does not silently reverse.
- Walter Fontaine [SME]: every step result keeps its occurred-at.

## Acceptance

### MOB-04-AC1: Checklist of 300 steps survives a kill

- **Given** a checklist with 300 steps and 120 results entered offline
- **When** the app is killed and reopened
- **Then** all 120 results are present and queued, each with its occurred-at, and after sync the server has exactly 120 step results

### MOB-04-AC2: Timer across a dead zone

- **Given** a timer started offline at 08:02 and stopped at 10:41
- **When** the ops sync
- **Then** one time entry of 2.65 hours exists with occurred-at 08:02 and a late flag only if the margin rule says so

### MOB-04-AC3: Parts issue applied once

- **Given** an offline scan-issue of 2 units from bin A-3 whose response is lost
- **When** the op is retried 3 times
- **Then** the server issues 2 units once (same X-Client-Operation-Id replay) and a shortfall case returns rejected with "Not enough stock in bin A-3" with no automatic reversal

### MOB-04-AC4: Note and reading offline

- **Given** a note of 600 characters and a reading of 71.5 psi
- **When** both are saved offline
- **Then** both appear in the sync center as waiting and apply once; the reading is deduplicated by SourceRef on a retry

## Out of scope here

Photos, scan, signature, closeout, create (own entries). Pack items (MR8-30).

## Test notes

unit (mobile): op codecs per route. RNTL: runner screens. e2e web: checklist offline. fault suite F1.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Checklist runner, time, readings, notes and parts issue offline: a 120-of-300 entered state survives a remount; the timer keeps a durable local start marker and queues ONE AddTime op at stop; readings validate inline; notes count against the 4000 cap; parts issue exactly once by its operationId.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/screens-tests/checklist-time.test.tsx`, `readings-notes.test.tsx`, `parts-issue.test.tsx`, `mobile/src/ops/__tests__/builders.test.ts`; fault suite F1 (500 sequences).
- **Amended or owed by ruling:** K8-40 (C4): the offline timer is a start marker plus one AddTime op (a queued start/stop pair cannot replay); C3: offline ops carry the standard late reason (see MOB-10, still Open for the reason field). K8-68: parts binId.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- NOT-PROVEN AC1: no live spec enters step results offline on Checklist and syncs them (w4b-checklist-closeout only navigates to open steps); the app-kill half is a DEVICE-OWED check (kill and reopen on a phone). Server contract only (R3ContractTests MOB-04-AC1).
- NOT-PROVEN AC2: no live spec runs the timer start/stop across an offline gap (offline-time.spec.ts never run; W5b-5b is a hand-added entry, not the timer).
- NOT-PROVEN AC3: no live spec issues parts offline, replays the op, or shows the shortfall "Not enough stock in bin A-3" as rejected.
- NOT-PROVEN AC4: no live spec saves a reading offline or shows note + reading waiting in the sync center (offline-entry.spec.ts never run); notes reach the server live only incidentally (w1-shared-phone).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Owner's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log.

- MOB-04-AC1: w6e1-checklist.spec.ts "E1-11 MOB-04-AC1: 300 steps, 120 results offline survive a kill, are queued with occurred-at, and the server gets exactly 120" passed [60/96] (on the web target the kill is a page reload, a new launch) - **verified live**; the native process kill on a phone build with SQLCipher - **resolved, device-owed: native kill on a device (gate4_evidence.md MOB-04 AC1)**.
- MOB-04-AC2: w6e1-time.spec.ts "E1-14 MOB-04-AC2 + MOB-10-AC4: an offline timer becomes one entry from its start ..." passed [75/96] (the timer runs 95 s, not 2 h 39 min - disclosed in the spec header); offline-time.spec.ts "an offline time entry reads \"Saved on this device\", survives a reload, then syncs to \"All sent\"" passed in dev_scratch/k8127/offtime2.log - **verified live**.
- MOB-04-AC3: w6e1-parts.spec.ts "E1-23/24 MOB-06-AC1 catalogue as-of + MOB-04-AC3: an offline issue retried after lost answers applies once; a shortfall is rejected" passed [67/96] (log evidence: four tries under one opId, issuedQuantity 2, one issue transaction) - **verified live**.
- MOB-04-AC4: w6e1-readings.spec.ts "E1-18 MOB-17-AC1 + MOB-04-AC4 + MOB-17-AC3: ... a 600-character note and 71.5 psi offline wait, carry the unit, and apply once" passed [68/96] and again 2/2 in dev_scratch/k8127/readings1.log; offline-entry.spec.ts "a note saved offline reads \"Saved on this device\" and survives reconnect to the sync center as sent" passed [9/96] - **verified live**.
