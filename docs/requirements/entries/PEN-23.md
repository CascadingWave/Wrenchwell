---
id: PEN-23
title: "Identity attestation and security contact"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-23 (CG-17; F3 CG6; REC-25, 33); grounding K3.md PEN-23"
tag: PARTIAL
decisions: ["PK3", "Addendum D8", "Addendum D28", "Addendum D30"]
owner-overlap: "PLT-13 (credentials, lockout alert), PLT-26 and PLT-27 (security reports), AM-05, PEN-20 (slot flag), PEN-25 (sign-only attestation), Notifications"
screens: ["User detail (existing) gets an Identity verification panel", "Organization settings (existing) gets a Security contact field"]
components: ["IdentityAttestationService", "user_identity_attestation", "SigningCore (attestation guard)", "NotificationData.SecurityContactsAsync", "Pipeline.RecordDeniedAsync (alert hook)"]
---

# PEN-23 - Identity attestation and security contact

## Requirement

Full source text: "**Identity attestation and security contact.** A user record has an **identity verification** field (method, verified by, date) that a pack can require before the user may sign. An admin can name a **security contact role** that receives alerts for repeated failed attempts and unauthorized-use attempts (PLT-13, PLT-26, PLT-27)"

Priority: Must (Run 2). Open question in source: PK3 (password aging owner; settled by AM-05).

## Grounding

Tag: PARTIAL. REUSE: administrator alerts for lockout and repeated failed signatures, the permission-denied audit event and report. NET-NEW: the identity verification record, the security contact role, the pre-sign guard, the unauthorized-use alert.

Evidence:
- Lockout alert `NotifyAdministratorsAsync(NotificationTypes.AccountLocked, ...)` (`SignInService.cs:317`, `BadgeService.cs:276`); repeated failed signatures `SafetyNoticeTypes.SignatureFailures = "signature.failures"` (`StartGateContracts.cs:119`) sent at `SignatureService.cs:334` and `:349` with a dedupe key (`:336`).
- Recipients: `NotificationData.AdministratorsAsync` = active holders of `notifications.administer` (`Notifications/Policies.cs:143-156`); types `account_locked` (`system-seed.json:40`, template `:641`) and `signature.failures` (`:81`, template `:682`).
- `SecurityActions.AccessDenied = "security.access_denied"` written by `RecordDeniedAsync` (`Pipeline.cs:314-335`); reported by `GET /audit/security` (`RecordsEndpoints.cs:25-29`). No notification is raised for a denial, only a report row.
- Not found by `identity_verif`, `IdentityVerif`, `security_contact`, `SecurityContact`, `id_check`, `unauthorized`, `UnauthorizedUse`.
- `app.app_user` (`M004:21-42`) has no identity verification columns; `app.qualification.verified_by` (`M004:282`) is for qualifications.

SAF findings for this row:
- SAF-23a: the "unauthorized-use" alert named for PLT-26/27 is not built (PLT-26 only reports). The alert is new here, defined as repeated permission denials on sensitive actions.
- SAF-23b: AM-05 cites PLT-13 for password aging, but the code and PLT-13 entry attribute the pack gate to PLT-12 AC4 (`SignInService.cs:190`, `PLT-13.md` line 70). Handled in AM-05.

## Design

Data (new migration, number assigned at build):
- `app.user_identity_attestation`: `org_id`, `id`, `user_id` (composite FK to `app.app_user`), `method_code text` (a value of the config list "Identity verification method"; the core seeds only `other`, packs add values, D30), `verified_by_user_id` (composite FK), `verified_on date`, `note text NULL`, `revoked_at timestamptz NULL`, `revoked_by`, `revoked_reason`, audit columns. CHECK `verified_by_user_id <> user_id`. Append-only: no DELETE grant, rows frozen except the write-once `revoked_*` columns (`tg_immutable_keys` plus a guard trigger, WW001). A new attestation is a new row; the current one is the latest unrevoked row.
- `app.tenant_configuration`: add `security_contact_role_id uuid NULL` (composite FK to `app.role`). Additive column on an S1 table, disclosed. NULL means administrators only, as today.
- `signature_slot_rule.require_identity_attestation` (PEN-20) is the pack requirement; it is checked per slot, not per person globally.

Service and code:
- `IdentityAttestationService` (Identity module) records and revokes; `IIdentityAttestations.HasCurrentAsync(userId, at)` is exposed in the Identity contracts for `SigningCore` (refusal 403 `signature_identity_unverified`, "Identity verification is required before you can sign this."). The work order path has no slot rule, so it is not affected.
- Security contact: `NotificationData.SecurityContactsAsync` returns active holders of `security_contact_role_id`. For `account_locked`, `signature.failures` and the new unauthorized-use notice, recipients are the contact role holders IN ADDITION to the administrators (never instead of them: administrators still reset a locked account).
- Unauthorized-use alert: `Pipeline.RecordDeniedAsync` counts `security.access_denied` events of one person on sensitive actions (`sign`, `approve`, `administer`, `override`, `verify`, ...); when the count reaches rule `security.unauthorized_alert_count` (default 3) within `security.unauthorized_alert_window_minutes` (default 15), one notice type `security.unauthorized_use` is sent per person per window (dedupe key, same pattern as `signature.failures`). Both rule values and the notice type and template are system seed data.
- Endpoints: `POST /users/{id}/identity-attestations` (`users.administer`), `POST /users/{id}/identity-attestations/{attId}/revoke` (`users.administer`), `GET /users/{id}/identity-attestations` (`users.view`), `PUT /settings/security-contact` (`configuration.administer`), `GET /settings/security-contact` (`configuration.view`).
- Audit events: `identity.attestation.recorded`, `identity.attestation.revoked`, `identity.securitycontact.changed`, `security.alert.unauthorized_use`. Retention: record type `user_identity_attestation` (event created, purge false, regulated; person record, not exempted). RS: identity, roles, audit. Protected attributes: attestation rows are never created by an import, a rule or the AI.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: "who checked that this person is who the record says" is an audit question; the answer must be a dated record, not a free-text note [INF].
- Priya Nair [SME]: the security contact is additive; a lockout alert that skips administrators leaves nobody able to reset the account [INF].

## Acceptance

### PEN-23-AC1: an attestation is recorded and shown
- **Given** administrator Priya Okafor and the user Eli Marsh
- **When** Priya records method `other` verified on 2026-11-13 for Eli
- **Then** a row exists with `verified_by = Priya`, `verified_on = 2026-11-13`, Eli's user record panel shows it, and `identity.attestation.recorded` was written in the same transaction

### PEN-23-AC2: a pack-required slot refuses an unverified signer
- **Given** a slot with `require_identity_attestation = true` and Sam Ortega with no attestation
- **When** Sam signs that slot on 2026-11-16 at 09:30 America/Chicago
- **Then** 403 `signature_identity_unverified`, nothing stored, `records.signature.refused` written; after an attestation by another administrator the same signing succeeds; a revoked attestation blocks again

### PEN-23-AC3: self-attestation and unknown method are refused
- **Given** administrator Priya
- **When** she attests herself, and separately sends a method code that is not in the list
- **Then** 422 `attestation_verifier_must_differ` and 422 `attestation_method_unknown`; nothing stored

### PEN-23-AC4: the security contact receives the alerts
- **Given** the role "Security Contact" named in settings with holder Tara Voss, and administrator Priya
- **When** Sam fails a password 5 times and is locked out, then fails signature factors repeatedly, then is denied `work_orders.sign` three times within 15 minutes
- **Then** Tara receives `account_locked`, `signature.failures` and one `security.unauthorized_use` notice, Priya receives the first two as before, the unauthorized-use notice is sent once per person per window (a fourth denial in the same window sends none), and with no role named only administrators receive them

### PEN-23-AC5: tenant isolation with a negative control
- **Given** an attestation and a security contact of organization A
- **When** an administrator of organization B lists them or sets A's role id as the contact
- **Then** B sees no row, A's ids answer 404, the setting is refused 404; the A administrator sees them (negative control)

### PEN-23-AC6: append-only and audit
- **Given** an attestation row
- **When** an owner-context UPDATE changes `method_code`, and an administrator revokes it with a reason
- **Then** the UPDATE is refused (WW001), the revoke sets the write-once columns and writes `identity.attestation.revoked`, and a second revoke is refused 409

## Out of scope here

Work order signing does not check attestation (no slot rule). Identity proofing itself (documents, scans) is not built. Password aging is AM-05.

## Open questions

- None; PK3 is settled by AM-05.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Scott (Gate 5). The orchestrator closes after merge.
- This entry: The user-detail identity panel and the security contact screen field are owed (finding R9-F9); the API and rules are built and tested.
