---
id: WOM-51-R8
title: "Server acceptance of device-attested offline signatures (simple level only)"
module: "Work orders (WOM) - signatures"
priority: Must
phase: run8
slice: "WS-C"
status: Resolved
source: "Business_Requirements/cmms-business-requirements.md line 128 (WOM-51); Addendum 5.5, D31, G9; grounding section 5 (SignRequest, SignatureStepUp, seal M044); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "WOM-51 (Module A, signature levels). Part 11 style first-signing credential rule is unchanged and online only."
decisions: ["Addendum D31", "R8-34"]
owner-overlap: "MOB-18, MR8-10, MR8-15 (rejected attestation goes to quarantine), PLT-22"
screens: ["scr-mob-signature"]
components: ["SignRequest.deviceAttestation", "SignatureStepUp", "signature record auth_method"]
---

# WOM-51-R8 - Server acceptance of device-attested offline signatures (simple level only)

## Requirement

Full source text (WOM-51, cmms-business-requirements.md line 128): "**Signature levels** (D12): simple (logged-in user; name, time and meaning recorded) and Part 11 style (full credentials at the first signing in a session, at least one component afterwards, per 11.200(a)(1)(i)). Core also has password aging, failed-login alerts and signature-to-record linking. Full validation support is a later regulated pack."

REUSE+: `SignRequest` gains an optional `deviceAttestation {method, deviceId, verifiedAt}` (additive within v1; OpenAPI regenerated). The server accepts it ONLY when the caller is a mobile-bearer session of the same user on a registered, unrevoked device AND the tenant signature level is simple; it then stores signer, occurred_at, recorded_at, meaning and `auth_method = device_pin_offline` so an auditor can tell the method. Any other case is refused: Part 11 tenant 422 `offline_signature_not_allowed`; a different user, unregistered or revoked device 403 (and the op is held in quarantine, not lost). The existing 429 throttle stays. Ruling R8-34: legal applicability of an offline simple signature stays with the licensee's counsel (no compliance claim is made).

Screens: scr-mob-signature. Round R3, workstream C.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the record must show which method signed it.
- Priya Nair [SME]: an attestation from the wrong user or a revoked device is never accepted.

## Acceptance

### WOM-51-R8-AC1: Accepted for the right session

- **Given** a simple-level tenant, user U on a registered active device and an attestation with method device_pin
- **When** the signature op is applied
- **Then** the signature exists with auth_method device_pin_offline, the signer, meaning, occurred_at and a separate recorded_at

### WOM-51-R8-AC2: Part 11 tenant refused (negative)

- **Given** a tenant with Part 11 style on
- **When** the same op arrives
- **Then** 422 offline_signature_not_allowed, no signature, and the app keeps the entry unsigned

### WOM-51-R8-AC3: Wrong user or revoked device (negative)

- **Given** an attestation naming a device that was revoked, and another with deviceId of a different user's device
- **When** each is applied
- **Then** 403 for both, no signature, and each op is held in quarantine for review

### WOM-51-R8-AC4: Tenancy

- **Given** a signature of organization A
- **When** organization B reads it
- **Then** 404

## Out of scope here

Online Part 11 flow (unchanged).

## Test notes

integration: acceptance matrix. isolation: MR8-23.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Server acceptance of device-attested offline signatures: M204 adds auth_method device_pin_offline coupled to the simple level by CHECK; SignRequest gains deviceAttestation; accepted only for a mobile-bearer session of the same user on the registered active device; Part 11 tenants 422 offline_signature_not_allowed; any mismatch 403.
- **Evidence:** Commit fc874c3 (R3a). Tests: `backend/tests/Wrenchwell.Tests.Integration/Run8/R3aSignatureTests.cs` 7/7 (M204 coupling probe included); structural migration-lock + OpenAPI pin 20/20; isolation via MR8-23.
- **Amended or owed by ruling:** K8-33 (RS): the R8-15 migration-order ruling named M200..M203 and does not forbid the later additive M204.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.
