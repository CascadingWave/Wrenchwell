---
id: MOB-18
title: "Signatures offline with device re-authentication; shared-device re-auth for every signature"
module: "Mobile and offline (MOB) - signatures"
priority: Must
phase: run8
slice: "WS-C"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 43 (MOB-18); Addendum 5.5, D31, G9; Business_Requirements MOB-18, WOM-51; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-18 (Module E). Server side acceptance is WOM-51-R8."
decisions: ["Addendum D31", "Addendum D5", "R8-33"]
owner-overlap: "WOM-51-R8, MOB-22 (workstation), MOB-19 (PIN), PLT-53-R8"
screens: ["scr-mob-signature"]
components: ["signature capture screen", "deviceAttestation builder", "re-auth prompt"]
---

# MOB-18 - Signatures offline with device re-authentication; shared-device re-auth for every signature

## Requirement

Full source text (MOB-18, cmms-business-requirements-E-mobile-and-offline.md line 43): "**Signatures work offline** (1b) and store signer, time and meaning (WOM-51); later signings in a session use a PIN or phone unlock where Part 11 style signing is on. **On a shared device (workstation mode, PLT-53 stations) every signature re-authenticates the signing user** (their own PIN or password); a phone unlock does not count as that user's identity there. **1a behavior:** signatures are captured online in the browser with the same signer, time and meaning"

REUSE the signature fields (signer, time, meaning, role) from `SignRequest`; NET-NEW offline path (G9: today the body carries a Credential, Pin or SecondFactor, so queuing a credential would store a secret). Offline the signer re-authenticates LOCALLY with their own app PIN and the queued op carries `deviceAttestation {method: device_pin, deviceId, verifiedAt}`, never a credential. On a shared device (workstation mode) EVERY signature re-authenticates the signing user with that user's own PIN or password; phone unlock does not count. Part 11 style (full credentials at first signing in a session) is refused offline: "Needs a connection to sign" and the entry stays queued unsigned. Ruling R8-33: no signature is ever applied from a queue without the server's own re-checks (WOM-51-R8).

Screens: scr-mob-signature. Round R3, workstream C.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the method is recorded as device_pin_offline so an auditor can tell; Part 11 style stays online.
- Priya Nair [SME]: no credential is ever queued or stored.
- Rosalie Thibodeaux [SME]: PIN or phone unlock, no supervisor standing over my shoulder.

## Acceptance

### MOB-18-AC1: Simple signature offline

- **Given** tenant signature level simple and the device offline
- **When** the technician signs with the app PIN
- **Then** the queued op holds signer, occurred-at, meaning and deviceAttestation with method device_pin, and no PIN or password value

### MOB-18-AC2: Shared device re-auth every time

- **Given** workstation mode with users A and B and phone unlock enabled
- **When** B tries to sign after A signed
- **Then** B must enter B's own PIN; a phone fingerprint is not accepted; two signatures need two entries

### MOB-18-AC3: Part 11 style refused offline (negative)

- **Given** a tenant with Part 11 style signing on and the device offline
- **When** the technician taps Sign
- **Then** the screen reads "Needs a connection to sign", no op is created for the signature and the entry stays unsigned and visible

### MOB-18-AC4: Wrong PIN

- **Given** 5 wrong PINs at signing
- **When** each fails
- **Then** the signature is not created, the failure counter of MOB-19 applies and the work entry is untouched

## Out of scope here

Server acceptance rules (WOM-51-R8).

## Test notes

unit (mobile): attestation builder, no secret in op. RNTL: shared-device flow.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Offline signatures by PIN re-entry through the unlock module with a device-row attestation; no credential can exist in an op body; Part 11 tenants offline get "Needs a connection to sign" and no op; workstation mode re-authenticates THAT user for every signature, phone unlock or biometric never counts.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close); 49dd1a3 (R4b review fix). Tests: `mobile/src/auth/__tests__/signing.test.ts`, `mobile/src/screens-tests/sign-screen.test.tsx`, `sign-k866.test.tsx`.
- **Amended or owed by ruling:** K8-33 (RS): simple level only offline (D31); the subject is the work_order_step. Owed real-device check: PIN re-authentication on a phone.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.
