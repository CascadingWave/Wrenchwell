---
id: MOB-23
title: "App registers the device and reports name, platform, app version, mode and unsynced count"
module: "Mobile and offline (MOB) - device registry (app side)"
priority: Should
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 48 (MOB-23); Addendum 3.4 (POST /mobile/devices), M10; Business_Requirements PLT-62; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-23 (Module E); the registry and revoke are PLT-62."
decisions: ["Addendum D14", "R8-40"]
owner-overlap: "PLT-62, MR8-09 (first device raises retention), MR8-12 (run report)"
screens: ["scr-mob-device", "scr-dev-list"]
components: ["src/device registry report", "POST /mobile/devices", "PUT /mobile/devices/{id}"]
---

# MOB-23 - App registers the device and reports name, platform, app version, mode and unsynced count

## Requirement

Full source text (MOB-23, cmms-business-requirements-E-mobile-and-offline.md line 48): "Each device is registered; an admin sees device, last sync and app version. The registry and revoke are specified in **PLT-62**; this row is the app side (it reports the details)"

NET-NEW app side over the PLT-62 server. At first signed-in start the app registers: install id (client UUIDv7), platform, device name (default the model, editable, at most 100 characters), OS version, app version and build, mode personal or workstation. It reports changes on every app version change and after each sync (last sync time, unsynced count, storage used). Ruling R8-40: the device secret returned once at registration is stored only in the keystore and authenticates quarantine intake and the wipe status poll; it is never shown, logged or sent on other routes.

Screens: scr-mob-device, scr-dev-list. Round R4, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: the admin must see which phone has which version and how much unsent work it holds.

## Acceptance

### MOB-23-AC1: First registration

- **Given** a first sign-in on an iPhone 15 running app 1.2.0
- **When** the app registers
- **Then** a mobile_device row exists with platform ios, name "iPhone 15", app version 1.2.0, mode personal, and the secret is held in the keystore only

### MOB-23-AC2: Report after sync

- **Given** a sync that leaves 2 entries waiting
- **When** the run is reported
- **Then** the registry row shows last sync time and last_unsynced_count 2

### MOB-23-AC3: Duplicate install id (negative)

- **Given** a second registration with the same install id by another user
- **When** it is sent
- **Then** it is refused 409 and the original owner is not disclosed

## Out of scope here

Admin view (MR8-21).

## Test notes

unit (mobile): registry report. integration: register, update, duplicate. isolation: MR8-23.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** Device report (PUT /mobile/devices/{id}: name, os, app version, build, unsynced count - never mode) and the sync-run report from the running app; admin list shows them; scr-mob-device.
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** AC3 amended by K8-51: a duplicate install keeps the generic sign-in refusal (no 409 - it would leak device inventory).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Stays Open.
- MOB-23-AC1 (first registration: platform ios, "iPhone 15", app 1.2.0, mode personal, secret in the keystore only): DEVICE-OWED (an iPhone build with the keystore); the app-version source is PROVEN-JEST w4b-app-version.test.tsx (build-time EXPO_PUBLIC_APP_VERSION / expo-constants, K8-99).
- MOB-23-AC2 (after a sync leaving 2 entries waiting the registry shows the last sync time and last_unsynced_count 2): NOT-PROVEN - no live spec leaves entries waiting and reads the device row (browser-reachable: GET /api/v1/devices as the administrator); device-push.spec.ts "this device" has no run log.
- MOB-23-AC3 (duplicate install id refused, owner not disclosed; amended by K8-51 to the generic sign-in refusal): PROVEN-JEST (backend integration, server-only AC) - R1aDeviceRegistryTests / R1aMobileAuthTests; neighbours green at W5c (w5cdev/neighbours.log, K8-106).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Integration: regression/20261114-0357/02-Integration.log (5187/5241 at 242e3a9; none of the 54 failures is in a class named below - all 54 are explained in K8-124..K8-126 and the failed classes rerun 362/362 in regression/20261114-0357/11-rerun-failed-classes.log); structural 1052/1052 at 47b49f3 (regression/20261114-0357/12-structural-47b49f3.log). Jest: dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped).

- MOB-23-AC1: first registration on an iPhone build with the secret in the keystore - **resolved, device-owed: iPhone build and keystore**; the app-version source is Jest w4b-app-version.test.tsx in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped); the device row on the web target renders in device-push.spec.ts "this device: name, app version and the unsynced count render ..." [6/96].
- MOB-23-AC2: w6e1-sync-states.spec.ts E1-09 passed [73/96]: a sync that leaves 2 entries waiting -> the administrator's GET /devices row shows the last sync time and the unsynced count 2 - **verified live**.
- MOB-23-AC3: R1aDeviceRegistryTests / R1aMobileAuthTests (duplicate install refused, owner not disclosed; generic refusal by K8-51) green in the full integration run - **verified (integration, server-only AC)**.
