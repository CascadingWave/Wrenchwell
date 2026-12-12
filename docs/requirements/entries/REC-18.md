---
id: REC-18
title: "Shared devices and badge sign-in at a Part 11 style signature"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-18 (S11 11.200(a)(2)); MOB-18; PLT-53; grounding G2 (REC-18); Addendum PD1, PD10"
tag: PARTIAL
decisions: ["PD1", "PD10", "D9", "D10"]
owner-overlap: "REC-15 (components), REC-19 (owner only), REC-30 (device check), PLT-53 badge service"
screens: ["pack records/:id signing dialog", "badge sign-in station"]
components: ["SignatureService.VerifyAsync", "SignatureService.PreVerifyAsync", "RecordSigningCore.VerifyAsync", "PackPinSigning"]
---

# REC-18 - Shared devices and badge sign-in

## Requirement

**Shared devices and badge sign-in.** On a shared device every Part 11 style signature re-authenticates the signer with their own credential. QR plus PIN sign-in (PLT-53) never satisfies a Part 11 style signature, and the operator and driver role cannot sign Part 11 style records. Acceptance: an operator badge session reaching a Part 11 style slot is refused with a message that names the reason; on a PLT-53 station a second signing by a different user asks that user for their own credentials. Priority: Must (Pack-1). Source: 11.200(a)(2); MOB-18; PLT-19; PLT-53.

## Grounding

Tag: PARTIAL.

- Device class: a badge session (`Session.Kind = "shared_device"`) or a declared shared device is shared; a mobile session on a workstation-mode device is shared (`Modules.Work.Contracts/SignatureContracts.cs:98-99`; `Modules.Identity/SignatureStepUp.cs:20-35`).
- Part 11 on a shared device asks both components and never relaxes (`Modules.Retention/RecordSigning.cs:108`). A PIN cannot satisfy Part 11 (`PackPinSigning.cs:40-47`).
- Operator and driver baseline holds no `pack_records` verb but holds `work_orders.sign` (`Modules.Tenancy/TenantProvisioning.cs:64`). A badge session ends if the person holds another role (`Modules.Identity/MfaAndSessions.cs:216-218`).
- Gap: a badge-session signer today fails with the generic `signature_factor_required`, not a named reason.

## Design

- Guard in `SignatureService.VerifyAsync` (after the session lookup, `Modules.Work/SignatureService.cs:217-221`; it covers pack record signing through `ISigningCeremony`) and in `PreVerifyAsync` (after the policy, `:266-278`; the work order Part 11 path): level Part 11 and `session.Kind == "shared_device"` gives 403 `signature_badge_session_not_allowed` ("A badge sign-in cannot give a Part 11 style signature. Sign in with your own password and code."). Not a failed attempt.
- Audited `records.signature.refused` (pack records) and `workorders.signature.refused` (new, work orders), through the required audit unit (PD10).
- A session that only declared a shared device or sits on a workstation-mode mobile device keeps today's rule (both components every time; relaxed refused). A simple-level slot still signs with the person's own PIN on a badge session (control).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): the refusal text must name the reason, not "invalid" [SME]. Field lens (Rosalie Thibodeaux persona): on a washdown tablet the fast path she wants is her own passkey, which Pack-1 does not offer for Part 11 (PD9); say so plainly [SME].

## Acceptance

### REC-18-AC1: operator badge session at a Part 11 slot is refused with the reason
- **Given** Alpha, Part 11 type `calibration_review`, Omar Diaz holding the Operator role signed in by badge and PIN on station ST-2
- **When** Omar posts a signing to the Part 11 slot with his PIN
- **Then** 403 `signature_badge_session_not_allowed` with the naming text, nothing stored, one `records.signature.refused` row with actor kind and session id, no failed attempt counted

### REC-18-AC2: a simple slot still signs with the own PIN (control)
- **Given** the same badge session and a simple-level slot that allows a PIN
- **When** Omar signs it with his own PIN
- **Then** the signature is stored with method pin, and a wrong PIN counts toward the badge lock as before

### REC-18-AC3: a second person on the station gives own credentials
- **Given** a personal session of Dana Ortiz left open on a workstation-mode device and Marcus Lee at the same station
- **When** Marcus tries to sign through Dana's session, then signs in as himself and signs with password and code
- **Then** the first attempt is refused (the signer is the session owner), the second is stored with Marcus's id, and a relaxed setting is refused on this device class

### REC-18-AC4: the work order Part 11 path agrees and a custom role cannot bypass (negative)
- **Given** organization setting `signature.part11_enabled` on, and a custom role holding `pack_records.sign` with a badge MFA exemption
- **When** the holder signs a work order Part 11 step and a pack record Part 11 slot from a badge session
- **Then** both are refused with the same code, a `workorders.signature.refused` row and a `records.signature.refused` row exist, and the same person in a personal session without an authenticator app gets `signature_second_factor_unavailable` (REC-15)

### REC-18-AC5: tenant isolation and audit failure
- **Given** Alpha's badge session and a Bravo record id
- **When** the badge session posts a signing to the Bravo record, and separately the refusal audit write is forced to fail on an Alpha record
- **Then** the Bravo id answers 404 with no row; the forced audit failure answers 500, never a clean 403 (PD10); control: a normal refusal on an Alpha record is 403 with its row

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC18_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
