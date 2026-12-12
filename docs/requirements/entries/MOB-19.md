---
id: MOB-19
title: "Biometric or PIN unlock, auto-lock and blanked app switcher"
module: "Mobile and offline (MOB) - device security"
priority: Must
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 44 (MOB-19); Addendum 5.2, D5; Business_Requirements DE5; PLT-19; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-19 (Module E). Encrypted local storage is MR8-11."
decisions: ["Addendum D4", "Addendum D5", "R8-24"]
owner-overlap: "MR8-11 (store), MOB-21 (offline sign-in), MOB-22, PLT-19-R8"
screens: ["scr-mob-unlock", "scr-mob-lock", "scr-mob-settings", "scr-mob-pin-setup"]
components: ["src/auth app lock", "PIN verifier (scrypt-class KDF)", "expo-local-authentication"]
---

# MOB-19 - Biometric or PIN unlock, auto-lock and blanked app switcher

## Requirement

Full source text (MOB-19, cmms-business-requirements-E-mobile-and-offline.md line 44): "**Biometric or PIN unlock**, automatic lock, encrypted local storage. **1a behavior:** no data is stored on the device by the web app beyond the session; the session timeout in PLT-19 applies"

NET-NEW. The app PIN is 6 digits minimum, stored only as a KDF verifier with a per-install salt (library choice recorded as a dependency decision); trivial PINs (all the same digit, ascending or descending runs) are refused. Biometric unlock is optional after a PIN exists. After 5 failed PINs (admin-set 3 to 10) the app requires an online re-authentication; it NEVER wipes automatically (D5: destroying records on failed PINs is the worse failure). Auto-lock after 120 seconds in the background or idle (admin-set 30 to 900 s) clears decrypted state; background sync may continue while locked because it exposes nothing. The app-switcher snapshot is blanked while locked. The store key is not biometric-bound, so changing a fingerprint never destroys data. Ruling R8-24: those numbers are conservative defaults to confirm with a practitioner and are rule data via `GET /mobile/config`.

Screens: scr-mob-unlock, scr-mob-lock, scr-mob-settings, scr-mob-pin-setup. Round R2, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: gloves and cold hands: biometric first, PIN second, and not every two minutes while I am mid-entry (the idle timer counts taps).
- Priya Nair [SME]: she wanted wipe on failed PIN; ruled against because it destroys unsynced records (RS).

## Acceptance

### MOB-19-AC1: PIN rules

- **Given** first run
- **When** the user enters 111111, then 123456, then 482915
- **Then** the first two are refused with the reason, the third is accepted and only its verifier (not the PIN) is stored

### MOB-19-AC2: Auto-lock clears state

- **Given** the app idle or backgrounded for 121 seconds
- **When** the user returns
- **Then** the lock screen shows, decrypted data is not in memory-visible views, the app-switcher image is blank, and a queued sync that was running continued

### MOB-19-AC3: Five failures force online sign-in, no wipe (negative)

- **Given** 5 wrong PINs
- **When** the fifth fails
- **Then** the app asks for an online sign-in; the queue and store are intact and after signing in the entries are still there

### MOB-19-AC4: Fingerprint change keeps data

- **Given** a re-enrolled fingerprint (simulated biometric change)
- **When** the user unlocks with the PIN
- **Then** the store opens and all entries are present

## Out of scope here

Offline sign-in period (MOB-21), workstation mode (MOB-22).

## Test notes

R2 note (Developer): AC1 and AC3 proven (unlock module + scr-mob-unlock: PIN rules, verifier-only storage, 30 s delay, fifth failure = online sign-in, nothing wiped); the store key is not biometric-bound by design (D5, AC4's substance). OPEN for the native-tier items of AC2/AC4: blanked app switcher and the platform biometric prompt are device-level and owed to the native validation pass.

R5 grounding (Developer, 2026-11-13, head 413ba3c): STILL OPEN for AC2 and AC4 code, not only device proof. Biometric unlock is NOT wired: expo-local-authentication is a dependency but nothing in mobile/src calls it (app/unlock.tsx offers the PIN only). App-switcher blanking is NOT built: app/_layout.tsx locks on background/inactive (appLock().background()) but renders no privacy cover and sets no OS snapshot protection. Auto-lock itself is built and tested (app/_layout.tsx AppState + 5 s idle ticker; app-entry-lock.test.tsx, lock-guard-r5.test.tsx); the non-biometric-bound key is D5 (store/keys.ts, keys.test.ts). Missing: the biometric prompt path, the blank app-switcher cover, their tests; then the owed real-device check.

unit (mobile): PIN rules, lock timer, failure counter. RNTL: lock screen. owed device check: biometric, app-switcher blank.

## Resolution (Run 8 R5b, 2026-11-13)

- **Built:** AC4: biometric unlock through expo-local-authentication (no new dependency) when enrolled and turned on at PIN setup; lockout, the 30-second delay and an expired offline grant are checked before any prompt; the phone passcode is refused as a fallback and a biometric success never resets the PIN failure counter (K8-79 (4)). AC2: a blank full-screen cover is drawn the moment the app goes inactive or to the background, and lifted on return.
- **Evidence:** r5b-biometric-lock.test.tsx (8), r5b-biometric-screens.test.tsx (10), r5b-privacy-cover.test.tsx (4); existing lock suites unchanged and green. Register K8-78, K8-79.
- **Amended or owed by ruling:** The real platform biometric prompt and the OS app-switcher snapshot on a physical phone are owed real-device checks (docs/install/mobile-build.md).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright runs are owed.

## Gate 4 evidence check (2026-11-13)

REOPENED by this Gate 4 evidence check (status Resolved -> Open): the R5b Resolution rests on Jest/RNTL only, and Scott's ruling needs live or end-to-end evidence through the real screens for every AC.
- MOB-19-AC1 (111111 and 123456 refused with the reason, 482915 accepted, verifier only): NOT-PROVEN live - every live run sets an accepted PIN on scr-mob-pin-setup (support-w1.ts), but no live spec enters the two refused PINs; verifier-only storage is Jest only.
- MOB-19-AC2 (auto-lock after 121 s, blank app switcher, queued sync continues): auto-lock half NOT-PROVEN live (browser-reachable: idle 121 s, then the unlock screen); app-switcher snapshot DEVICE-OWED (OS snapshot / FLAG_SECURE on a phone).
- MOB-19-AC3 (five wrong PINs -> online sign-in, queue and store intact): NOT-PROVEN live - browser-reachable on scr-mob-unlock; Jest only.
- MOB-19-AC4 (re-enrolled fingerprint, PIN unlock keeps data): DEVICE-OWED (platform biometric prompt; residual risk K8-84).

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log.

- MOB-19-AC1: w6e1-lock.spec.ts "E1-04 MOB-19-AC1: 111111 and 123456 refused with the reason, 482915 accepted, the PIN in no storage" passed [65/96] - **verified live**.
- MOB-19-AC2: w6e1-lock.spec.ts "E1-05 MOB-19-AC2/AC3: idle 125 s locks; five wrong PINs ask for an online sign-in; the queued note survives and sends once" passed [66/96] - **verified live** for the lock and the continuing queue; the blank app-switcher image - **resolved, device-owed: OS snapshot / FLAG_SECURE on a phone (spec header E1-05)**.
- MOB-19-AC3: the same E1-05 [66/96] - **verified live**.
- MOB-19-AC4: re-enrolled fingerprint, PIN unlock keeps the data - **resolved, device-owed: platform biometric prompt on a phone (residual risk K8-84)**.

Live tests run after the K8-119/K8-120 lock fixes (the personal lockout survives a token refresh): w6e1-lock 2/2 in the regression above.
