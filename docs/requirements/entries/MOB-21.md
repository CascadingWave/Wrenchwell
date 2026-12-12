---
id: MOB-21
title: "Offline sign-in for an admin-set period with a server-issued grant"
module: "Mobile and offline (MOB) - offline identity"
priority: Must
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 46 (MOB-21); Addendum 5.2, D4, D3; Business_Requirements DE5; PLT-13; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-21 (Module E). 1a: browser sign-in with the PLT-13 policy."
decisions: ["Addendum D3", "Addendum D4", "Addendum D37", "R8-25"]
owner-overlap: "MR8-05 (online grant), MOB-19, MOB-09 (quarantine at apply), PLT-19-R8"
screens: ["scr-mob-signin", "scr-mob-lock", "scr-mob-grant-expired"]
components: ["offline grant (HMAC)", "src/auth grant check", "GET /mobile/config offline period"]
---

# MOB-21 - Offline sign-in for an admin-set period with a server-issued grant

## Requirement

Full source text (MOB-21, cmms-business-requirements-E-mobile-and-offline.md line 46): "**Offline sign-in** using cached credentials for an admin-set period; session timeout configurable. **1a behavior:** browser sign-in with the PLT-13 policy; the session timeout applies"

NET-NEW. At the last successful online sign-in the server issues an offline grant `{userId, deviceId, issuedAt, expiresAt}` signed with a Data Protection key. Offline unlock needs the local PIN or biometric AND an unexpired grant. Default period 48 hours (admin 1 hour to 14 days). After expiry the app is a read-only lock screen "Sign in online to continue"; the queue is kept and syncs after online sign-in. The grant is an advisory gate: every offline write is re-authorised by the server at apply, so a user deactivated or a device revoked meanwhile ends in quarantine (MR8-15), not in a lost entry. Native MFA is TOTP or recovery code; passkey and SAML are PARTIAL (MR8-33) and the sign-in screen says "Not available in the app yet". Ruling R8-25: tampering with the stored expiry fails the signature check, and a device clock set backwards cannot extend a grant beyond the issuedAt plus period measured against the last server time seen.

Screens: scr-mob-signin, scr-mob-lock, scr-mob-grant-expired. Round R2, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a full shift and a weekend in dead zones without a re-login.
- Priya Nair [SME]: 48 hours is the DE5 compromise; shorter is stricter and admin-set.

## Acceptance

### MOB-21-AC1: Inside the period

- **Given** a grant issued 47 hours ago and the device offline
- **When** the technician unlocks with the PIN
- **Then** the app opens to my day offline

### MOB-21-AC2: After the period

- **Given** a grant issued 49 hours ago and the device offline
- **When** the technician tries to unlock
- **Then** a read-only lock screen "Sign in online to continue" shows, the queue is untouched, and after an online sign-in the queue syncs

### MOB-21-AC3: Tampered grant (negative)

- **Given** the stored grant with expiresAt edited by 10 days
- **When** it is checked
- **Then** the signature check fails and the app treats it as expired

### MOB-21-AC4: Deactivated while offline

- **Given** the user was deactivated 2 hours into the offline period and made 3 entries
- **When** the device comes online
- **Then** the 3 ops reach quarantine intake with reason user_deactivated, not applied, and the device reports "3 entries are held for administrator review"

## Out of scope here

Native passkey and SAML (MR8-33).

## Test notes

unit (mobile): grant verification, clock rules. integration: grant issue, quarantine path (F9).

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Stays Open.
- MOB-21-AC1 (grant 47 h old opens offline) and MOB-21-AC2 (49 h -> read-only lock, queue untouched, syncs after sign-in): PROVEN-JEST (unlock/grant suites) - a browser cannot present a server-issued grant aged 47/49 hours without moving the device clock against the server-checked token times.
- MOB-21-AC3 (tampered grant fails the signature check): NOT-PROVEN - the device does no signature check (auth/session.ts parses the payload only); editing exp alone is caught, editing iat and exp together passes (audit slice B). Needs a build or an AC amendment ruling.
- MOB-21-AC4 (user deactivated while offline: 3 ops reach quarantine as user_deactivated; "3 entries are held for administrator review"): NOT-PROVEN - the live w1-refusal-routing "MOB-21-AC4 / MR8-19-AC3" test proves a 403 (order reassigned away) reaching the server quarantine (green w5bdev/regress-w1w2.log, w5cdev/reg_w1.log), not a deactivated user (401 path, reason user_deactivated) and not the held-for-review wording.

## Gate 4 status (2026-11-14)

Stays **Open** (register K8-129): at least one acceptance criterion lacks the evidence Owner's Gate 4 rule needs (K8-87). Paths are under Runs/Run8/work/; "[n/96]" is the test's line in regression/20261114-0357/10-e2e-mobile.log (Gate 4 full regression, head 242e3a9).

- MOB-21-AC1 / MOB-21-AC2: unlock and grant suites (src/auth/__tests__/unlock.test.ts) in dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped) - a browser cannot age a server-issued grant 47 or 49 hours - Jest-proved under the rule.
- MOB-21-AC3: **MISSING** - as written the AC needs a signature check on the device; K8-117 ruling (1): the grant is sealed with server-only ASP.NET Data Protection, so the device cannot verify a signature; a device bound was adopted instead (a grant issued after the last server time seen, or longer than the admin-set period, reads expired; Jest src/auth/__tests__/w6e2-grant-signature.test.ts) and the server re-validates every write at sync. A public-key signature on the grant is owed hardening, marked "for Owner". Owed: Owner's ruling - amend the AC to the device bound, or build the public-key signature.
- MOB-21-AC4: w6e2-held.spec.ts "E2-12 MOB-21-AC4: a technician deactivated while offline - 3 entries reach the quarantine as user_deactivated, the phone says 3 are held" passed [80/96] - **verified live**.

## Resolution (Gate 5 prep, 2026-11-15)

Status Open -> **Resolved** (register K8-138). Every acceptance criterion has the evidence below. Rule: Owner's rule (K8-87) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Paths are under Runs/Run8/work/ unless named. Final code head 267b81c (K8-136); the later commits up to 074d95ae change only the decision register and scripts/perf/run8-measure.mjs (git diff 267b81c..074d95ae). Each log line cited was read on disk for this block.

- MOB-21-AC1 / MOB-21-AC2: the unlock and grant suites (src/auth/__tests__/unlock.test.ts and the grant tests) green in the final-head full Jest dev_scratch/k8137/04-jest.log ("Test Suites: 162 passed, 162 total"; "Tests: 8 skipped, 891 passed, 899 total") - a browser cannot present a server-issued grant aged 47 or 49 hours - **verified (Jest where a browser cannot reach, K8-87; unchanged from K8-129)**.
- MOB-21-AC3: built per Owner's ruling K8-130 (public-key signature, AC kept as written) in K8-131 (51387f5; ES256, installation key, kid, verifier @noble/curves on every target). Live: e2e-mobile/k8130-grant-signature.spec.ts "G-1 MOB-21-AC3: genuine grant unlocks offline; iat and exp moved +2 days together are refused; grantKey has no d..." and "G-2 MOB-21-AC3: iat and exp moved -1 day together (passes the K8-117 bound) are refused by the signature alone" - "2 passed" in dev_scratch/k8127/k8130-run2.log and dev_scratch/k8127/k8130-run3.log (f86b3f3) and "2 passed (4.4m)" at the final code head in dev_scratch/k8127/k8137-k8130.log (22:39:50 line of k8137-step5.log). The AC literal (expiresAt alone edited by +10 days -> expired) is Jest src/auth/__tests__/k8130-grant-signature.test.ts "exp edited alone by +10 days (the AC literal) -> expired", in the full Jest above (k8130 suites 27/27, K8-131). Server side: integration K8130GrantSignatureTests (4 tests: the real sign-in's grant verifies with the config's key and carries the session's identity; same kid and key across two sign-ins; org A's grant never passes for org B's device; no private key member in any answer) all "Passed" in dev_scratch/k8137/03-integration.log (17 classes, "Total tests: 215", "Passed: 215", exit 0); unit K8130GrantSignatureTests 11/11 (K8-131; unit 2114/2114 with K8130 included, K8-136) - **verified live**.
- MOB-21-AC4: w6e2-held.spec.ts "E2-12 MOB-21-AC4: a technician deactivated while offline - 3 entries reach the quarantine as user_deactivated, the phone says 3 are held" passed [80/96] in regression/20261114-0357/10-e2e-mobile.log (242e3a9) and w6e2-held 4/4 at the final code head (dev_scratch/k8127/k8137-step5.log "w6e2-held.spec.ts :: 4 passed (3.4m)"; K8-136 F1 kept the user_deactivated route to the intake) - **verified live**.

Carried, for Owner's eye (not blocking this entry): CSE final review reviews/cse_final_f86b3f3.md F3 (Low) - the pinned public key sits in the same keystore as the grant, so the signature does not protect against an attacker who can write the keystore; the AC is met as worded ("refuses a tampered grant"); F5 (Low, key pinned only after a real sign-in's config fetch) and F7 (Low, unverified grant claims read in three non-unlock places) carried unchanged (K8-136). K8-131 (1) the u/d/o claims check runs only when the value is stored (CSE I1 agrees low risk). Release note (K8-131 (2)): existing installs read the grant expired until one online sign-in pins the key.
