---
id: MOB-20
title: "Remote wipe with final sync, unsynced count and \"wipe now or wait\""
module: "Mobile and offline (MOB) - device security"
priority: Should
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 45 (MOB-20); Addendum 5.3, D15, D26, D32; Business_Requirements DE5; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-20 (Module E), PLT-62. Revoke never deletes server data."
decisions: ["Addendum D15", "Addendum D26", "Addendum D32", "R8-41"]
owner-overlap: "PLT-62, MR8-15 (intake), MR8-11 (erase), MR8-21 (admin screen)"
screens: ["scr-mob-device", "scr-dev-detail", "scr-mob-wipe"]
components: ["POST /devices/{id}/wipe", "/cancel-wipe", "GET /mobile/devices/{id}/status", "src/device wipe handler"]
---

# MOB-20 - Remote wipe with final sync, unsynced count and "wipe now or wait"

## Requirement

Full source text (MOB-20, cmms-business-requirements-E-mobile-and-offline.md line 45): "**Remote wipe** through the customer's device management; an admin can revoke a device (PLT-62). **Before a wipe runs, the app attempts a final sync** if the device is reachable, for an admin-set short window; if it cannot sync, the admin sees the count of unsynced entries and chooses to wipe now (logged, loss accepted) or wait. Revoking a device never deletes what the server already holds"

NET-NEW app-level wipe (no MDM dependency; a customer MDM wipe stays additive). The app learns of `wipe_requested` on its next server contact or by the device-secret poll `GET /mobile/devices/{id}/status`, which is allowed for revoked devices. It attempts a final sync inside an admin-set window (default 120 seconds), reports the unsynced count through quarantine intake, then erases the store, files and keys and acknowledges. If the device cannot be reached the Administrator sees the last known unsynced count and chooses "Wipe now (loss accepted, logged)" or "Wait". Revoke never deletes server data. Ruling R8-41: after a wipe the app shows "This device was removed by your administrator" and holds no data.

Screens: scr-mob-device, scr-dev-detail, scr-mob-wipe. Round R4, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: wipe after final sync; the admin sees how many entries are at risk.
- Rosalie Thibodeaux [SME]: warn me before I lose today's work.
- Walter Fontaine [SME]: loss accepted only by a logged administrator choice.

## Acceptance

### MOB-20-AC1: Reachable device

- **Given** a device with 4 unsynced entries and an online connection, wipe requested
- **When** the app learns of it
- **Then** within the 120 second window the 4 entries are sent, the unsynced count 0 is reported, the store, files and keys are erased, and `mobile.device.wipe_acknowledged` is audited

### MOB-20-AC2: Unreachable device

- **Given** a device offline with last known unsynced count 7
- **When** the Administrator opens the device
- **Then** the screen says "7 entries not yet sent" with the buttons Wipe now (loss accepted, logged) and Wait, and choosing Wipe now writes `mobile.device.wipe_confirmed` with the count and reason

### MOB-20-AC3: Server data kept (negative)

- **Given** a wiped device
- **When** the server records are checked
- **Then** every record the device had sent is intact and revoke deleted nothing

### MOB-20-AC4: Nothing left on the device

- **Given** a wiped device
- **When** the file system and database are searched for a sentinel entry text
- **Then** nothing is found and the app shows only the removal message

## Out of scope here

MDM integration.

## Test notes

unit (mobile): wipe handler, final-sync window. integration: status poll for revoked device, counts. owed device check: real wipe.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** Remote wipe: admin request (final-sync window or wipe now), cancel, revoke allowed mid-wipe; device-secret status channel; the app's poller, final sync, acknowledge, LocalStore + keystore erase; unsent entries go to the quarantine intake (K8-60); scr-mob-wipe.
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** A real wipe on a physical device is an owed device check.
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.
