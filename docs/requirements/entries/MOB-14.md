---
id: MOB-14
title: "Push on the device: registration, notification routing without trusting the payload, quiet hours display"
module: "Mobile and offline (MOB) - push (app side)"
priority: Must
phase: run8
slice: "WS-F"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 34 (MOB-14); Addendum 2.3, 5.7, D17, M10; Business_Requirements MOB-14, MOB-29; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-14 (Module E). Live push is PARTIAL by ruling."
decisions: ["Addendum D16", "Addendum D17", "Addendum D18", "R8-48"]
owner-overlap: "PLT-27-R8, WOM-33-R8, MR8-20, MR8-22 (deep links)"
screens: ["scr-mob-settings", "scr-mob-myday", "scr-mob-notifications", "scr-mob-push-prefs"]
components: ["src/push", "expo-notifications", "notification router"]
---

# MOB-14 - Push on the device: registration, notification routing without trusting the payload, quiet hours display

## Requirement

Full source text (MOB-14, cmms-business-requirements-E-mobile-and-offline.md line 34): "**Push notifications** for assignment and emergency, with quiet hours (emergencies override). The push and reachability model is MOB-29. **1a behavior:** in-app and email notifications with escalation (PLT-27); push is 1b (accepted by the Orchestrator 2026-10-31, PD6)"

NET-NEW app side. The app registers its token ONLY with the licensee's server (no vendor SDK that phones home), after the user opts in. A received notification is treated as a hint only: tapping it opens the app, the unlock screen comes first, then the app fetches the detail over the authenticated API using the opaque notification id; nothing in the payload is trusted for navigation. Settings show the user's quiet hours (server-side preference) and which types override them (emergency). With provider `fake` (tests and the web target) the notification appears as an in-app notice. Ruling R8-48: lock-screen payload text is generic, and the app icon badge is not used.

Screens: scr-mob-settings, scr-mob-myday, scr-mob-notifications, scr-mob-push-prefs. Round R4, workstream F.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: one tap from the push to the job after unlock.
- Priya Nair [SME]: a forged push must not be able to open an arbitrary screen.

## Acceptance

### MOB-14-AC1: Opt-in and register

- **Given** a user enabling push
- **When** the toggle is switched on
- **Then** the token is registered with the licensee server only and no other host is contacted

### MOB-14-AC2: Tap needs unlock

- **Given** a locked app and a push for notification id N
- **When** the user taps it
- **Then** the lock screen shows first, then the notification detail is fetched by id N from the API

### MOB-14-AC3: Forged payload (negative)

- **Given** a push whose data contains a deep link to an admin screen and a URL
- **When** it is tapped
- **Then** nothing navigates from payload data; only the notification id is used and an unknown id shows "Notification not found"

### MOB-14-AC4: Fake provider in web

- **Given** provider fake on the web target
- **When** an assignment is made
- **Then** the in-app notice appears and no push token is requested

## Out of scope here

Provider delivery on a real device (owed device check).

## Test notes

unit (mobile): router, payload handling. RNTL: settings. owed device check: real push receipt.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** App push registration with the token source per provider (K8-63), router that uses only the notification id and opens detail after unlock (R8-48), generic text, badge count off, push-prefs and notifications screens.
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** Real push receipt on a physical device is an owed device check (the shipped provider is the fake).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC2 DEVICE-OWED (a real push tap on a locked phone -> unlock -> fetch by id); AC3 PROVEN-JEST (push/router id-only routing and "Notification not found" - Jest in w5cdev/jest_full.log; the web target has no OS push to tap).
- NOT-PROVEN AC1: no live spec (device-push.spec.ts never run); and the opt-in semantic deviates - registration fires at every sign-in, not when the toggle is switched on (audit MOB-14-AC1) - needs a fix or a ruling; the real OS token is DEVICE-OWED.
- NOT-PROVEN AC4: no live spec makes an assignment with the fake provider and checks the in-app notice and that no token is requested; the audit found nothing raises an in-app notice when an assignment arrives.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Owner's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Jest: dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped).

- MOB-14-AC1: w6e2-push-scope.spec.ts "E2-14 MOB-14-AC1: push registers only when the person switches it on, with the licensee server only" passed [91/96] and 3/3 in dev_scratch/k8127/pushscope1.log (registration on the switch-on Save, ruling K8-107 (4)) - **verified live**; a real OS push token - **resolved, device-owed: OS token on a phone build**.
- MOB-14-AC2: a real push tap on a locked phone -> unlock -> fetch by id - **resolved, device-owed: OS notification tap (no OS push on the web target; gate4_evidence.md MOB-14 AC2)**.
- MOB-14-AC3: src/push/__tests__/router.test.ts (id-only routing, "Notification not found") in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped) - the web target has no OS push payload to forge - **resolved, device-owed: forged OS payload on a phone**.
- MOB-14-AC4: w6e2-push-scope.spec.ts "E2-15 MOB-14-AC4: provider fake - an assignment shows the in-app notice and no push token is requested" passed [92/96] (log evidence: the notice "Work order assigned: Work order WO-000599"; hosts ["127.0.0.1:8082"]) - **verified live**.
