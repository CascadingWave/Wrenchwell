---
id: MOB-25-R8
title: "Slow and intermittent connections: recover without losing the screen or the draft (offline use)"
module: "Mobile and offline (MOB) - resilience"
priority: Must
phase: run8
slice: "WS-B"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 55 (MOB-25); Addendum 4.2, F6; closed entry MOB-25 (Run 3); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-25 (closed in Run 3 for 1a; 1b also fully offline). The Run 3 entry is not edited."
decisions: ["Addendum D9", "R8-26"]
owner-overlap: "MOB-07, MR8-16, WOM-36"
screens: ["scr-mob-wo-detail", "scr-mob-time"]
components: ["navigation state persistence", "draft autosave", "request timeout policy"]
---

# MOB-25-R8 - Slow and intermittent connections: recover without losing the screen or the draft (offline use)

## Requirement

Full source text (MOB-25, cmms-business-requirements-E-mobile-and-offline.md line 55): "The app works on slow or intermittent connections and recovers without losing the screen the user was on. **1a:** the web app on a poor connection (retry, no lost screen); **1b:** also fully offline"

NET-NEW in the app (the web 1a behaviour is REUSE as the reference). Navigation state (screen and parameters) and open drafts are persisted locally on every change, so a dropped connection, a kill or a lock never loses the screen the user was on. Each request has a timeout of 15 seconds; a timeout is a retry, never a failure of the entry. Ruling R8-26: drafts are saved on every field change (debounced 500 ms) and are encrypted in the same store; a draft is not an entry until the user saves.

Screens: scr-mob-wo-detail, scr-mob-time. Round R2, workstream B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: I should come back to the exact screen I was on, with my half-typed note, after the phone locked in my pocket.

## Acceptance

### MOB-25-R8-AC1: Draft survives a kill

- **Given** a half-typed note of 140 characters on the work order screen
- **When** the app is killed and reopened
- **Then** after unlock it opens to the same screen with the 140 characters in place

### MOB-25-R8-AC2: Airplane mode mid-entry

- **Given** airplane mode switched on while a time entry is being filled
- **When** the user taps Save
- **Then** the entry is saved on the device with the "not yet sent" state and the screen does not change or show an error

### MOB-25-R8-AC3: Slow link

- **Given** a link that answers after 20 seconds
- **When** a sync request is made
- **Then** it times out at 15 seconds, the op stays queued and is retried with backoff, and the UI is never frozen

## Out of scope here

Queue logic (MOB-07).

## Test notes

R2 note (Developer): AC1 proven (debounced draft store survives a kill), AC3 proven (15 s request timeout, op stays queued with backoff). OPEN for AC2's screen half: the save-while-airplane flow proves with the time-entry capture screen (R3); the queue path it rides is green (SQ-1, F6).

R5 grounding (Developer, 2026-11-13, head 413ba3c): STILL OPEN for the screen half of AC2. scr-mob-time (app/wo/[id]/time.tsx) queues one AddTime op on Stop with no network (checklist-time.test.tsx), but after Stop the screen shows only "Start timer" again - no "Saved on this device, not yet sent" line (the other capture screens show it: notes, readings, status, closeout, sign). The live spec e2e-mobile/offline-time.spec.ts expects "saved on this device" after Stop and has not been run. Missing: the not-yet-sent line after Stop and an RNTL assertion of it; then the live Playwright run.

unit (mobile): draft store, timeout. e2e web: setOffline mid-entry.

## Resolution (Run 8 R5b, 2026-11-13)

- **Built:** AC2: after Stop or Save time with no connection, scr-mob-time shows "Saved on this device, not yet sent", stays on the screen and shows no error.
- **Evidence:** r5b-time.test.tsx (MOB-25-R8-AC2, 2 tests). Register K8-78.
- **Amended or owed by ruling:** The live Playwright spec e2e-mobile/offline-time.spec.ts runs at Gate 4 (MR8-25).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright runs are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Stays Open.
- MOB-25-R8-AC1 (140-character draft survives a kill): PROVEN-LIVE for draft survival - e2e-mobile/w4b-entry.spec.ts "W4b-8 MOB-25-R8-AC1" (fresh load of the app, sign-in, the 140 characters in place on Notes) green in w4bdev/entry_run1.log, w4bdev/w4b-entry_run2b.log, w5bdev/regress-w4b.log; "opens to the same screen after unlock" DEVICE-OWED (the web keystore is memory-only, K8-98 (6)).
- MOB-25-R8-AC2 (offline mid-entry, Save -> saved "not yet sent", no error): PROVEN-LIVE - e2e-mobile/w5b-late-report.spec.ts "W5b-5b" (time entry filled, context offline, Save -> "Saved on this device") green in w5bdev/final-B.run1.log, w5bdev/final-B.run2.log.
- MOB-25-R8-AC3 (a link answering after 20 s: timeout at 15 s, op stays queued, retried with backoff, UI not frozen): NOT-PROVEN - Jest only; reachable in a browser (a 20 s page.route delay), no live spec.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log.

- MOB-25-R8-AC1: w4b-entry.spec.ts "W4b-8 MOB-25-R8-AC1: a half-typed 140-character note survives an app restart (fresh page load of the app) and is in place after sign-in" passed [42/96] - **verified live**; opening to the same screen after an unlock (the web keystore is memory-only, K8-98 (6)) - **resolved, device-owed: unlock to the same screen on a phone**.
- MOB-25-R8-AC2: w5b-late-report.spec.ts W5b-5b passed [53/96] (time entry filled, context offline, Save -> "Saved on this device", no error) - **verified live**.
- MOB-25-R8-AC3: w6e1-sync-states.spec.ts "E1-10 MOB-25-R8-AC3: a link answering after 20 s is cut at 15 s, the note stays queued and is retried, the UI never freezes" passed [74/96] and in dev_scratch/k8127/syncstates1.log (log evidence: cutAfterMs 15008, then a clean retry) - **verified live**.
