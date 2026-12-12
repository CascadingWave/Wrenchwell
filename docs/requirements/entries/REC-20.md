---
id: REC-20
title: "Credential reset for a signer needs two people; the new secret is set by the user"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R2"
status: Resolved
source: "F3 file row REC-20 (S11 11.200(a)(3)); PLT-13; grounding G2 (REC-20); Addendum PD10, PD12"
tag: PARTIAL
decisions: ["PD10", "PD12", "D8", "D35"]
owner-overlap: "REC-32 (R3 recall kinds on the same table), REC-33 (R3 signing disable cleared by reset), REC-35 (R3 flagged resets into the access review), REC-31 (R3 aged password at signing), REC-15 (no factor means no signing)"
screens: ["users/:id (credential reset)", "administration/credential resets", "sign-in (change password)"]
components: ["CredentialResetService", "app.credential_reset_request (M270)", "MfaService.ResetForUserAsync (wrapper)", "SignInService (must_change)", "SignatureService.VerifyAsync", "IApprovalPolicy.EnsureSeparateApprover", "INotifier"]
---

# REC-20 - Credential reset by two people

## Requirement

**Use by anyone else needs collaboration of two or more people.** For a user who holds a Part 11 style signing permission, a password reset or a second-factor reset needs an administrator and the approval of a second administrator where one exists. The administrator never sees or sets the new secret (the user sets it at first use). The user is told by email and in-app, and the event is audited. Where only one administrator exists, the reset is allowed and flagged for later review. Acceptance: a reset by one administrator with a second available stays pending until the second approves; after the reset the user must set a new secret before signing. Priority: Must (Pack-1). Source: 11.200(a)(3); PLT-13 (MFA recovery needs a second administrator where one exists).

## Grounding

Tag: PARTIAL.

- Today: `MfaService.ResetForUserAsync` (`Modules.Identity/MfaAndSessions.cs:105-115`) is immediate, one administrator, never self, reason required, ends all sessions, audits `security.mfa_reset`; route `Api/Endpoints/IdentityEndpoints.cs:217-221`. No notice is sent although `mfa_reset` is seeded (`Data/Seed/system-seed.json:69,768`).
- Password reset is self-service by emailed single-use link; the user sets the secret (`Modules.Identity/PasswordReset.cs:35-90,99-122`).
- `credential.must_change` exists and is never read; only three assignments to false (`PasswordReset.cs:111`, `SignInService.cs:261`, `UserAndRoleServices.cs:648`).
- A reusable second-approver service exists: `IApprovalPolicy.EnsureSeparateApprover` (`Modules.Config/ConfigChangeLog.cs:120`; G2 said `:106`), used by `StepUpSettingService` (`RecordSigning.cs:970`). Table template: `record_type_step_up_setting` (`Data/Migrations/Sql/M095_SignaturesIdentitySignOff.sql:377-417`).
- The stale comment in `Hosting/BreakGlass.cs` claiming a second administrator is not implemented for ordinary signers (per grounding, not re-read).

## Design

- Table `app.credential_reset_request` (M270; spec 3.1): kinds listed for R3 too, R2 implements `password` and `second_factor`; statuses `pending`, `applied`, `rejected`, `cancelled`, `expired`; `flagged_single_admin`; partial unique index one pending per user and kind; composite key, FORCE RLS, no DELETE, state guard, isolation class `Run15CredentialResetIsolationTests` with `NC1_` and `NC2_`.
- Holder of a signing permission: active `pack_records.sign` at any site (own role or live team), an active sign-only account, or an active slot roster entry (`SigningHolders.IsHolderAsync`). Not a holder: applied at once as today (a control).
- Holder with a non-empty approver pool (active `users.administer` holders other than the requester and the target): `pending`, nothing changes, `credential_reset_pending` to the pool. Approver is another administrator, never the requester or the target (403 `credential_reset_self_approval`). Approval applies in the same transaction; two approvals at once: one applies, one 409 `credential_reset_not_pending`; a request past `expires_at` (rule `identity.credential_reset_pending_hours`, default 72) answers 409 `credential_reset_expired`.
- Holder with an empty pool (a sole administrator): applied at once, `flagged_single_admin = true`, `credential_reset_flagged` to the security contact role and administrators, listed through `GET /credential-resets?flagged=true` for the R3 access review.
- Apply second factor: factors inactive, unused recovery codes voided, sessions ended; apply password: `must_change = true`, sessions ended, a single-use link issued to the person only (never shown to the administrator). The person is notified in-app and by email.
- `must_change`: `SignInService` returns `password_expired` with a change ticket, `ChangeExpiredPasswordAsync` accepts the change when aged OR `must_change`; both ceremonies refuse 403 `signature_credential_reset_pending` while it is true (not a failed attempt).
- The self-service forgot-password link for a signer stays (the person sets the secret; the second factor still stands in the way at signing); recorded as a ruling for Owner.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Platform lens (Priya Nair persona): no administrator may ever know or set a secret, and a pending request must not leave the user locked out silently, so the notice and the expiry matter [SME]. Records lens (Walter Fontaine persona): a sole-administrator plant cannot wait for a second person; the flag is the compromise [SME].

## Acceptance

### REC-20-AC1: second administrator available, the reset stays pending
- **Given** Alpha with administrators Imani Okafor and Lee Park, signer Marcus Lee holding `pack_records.sign` with an authenticator app
- **When** Imani requests a second-factor reset of Marcus with a reason, and later Lee approves
- **Then** after the request Marcus's factors and sessions are unchanged and `credential_reset_pending` reaches Lee; after approval the factors are inactive, sessions ended, Marcus is told in-app and by email, `identity.credentialreset.requested|approved|applied` rows exist, and Marcus cannot give a Part 11 signature until he enrols again

### REC-20-AC2: the requester and the target cannot approve (negative)
- **Given** the pending request of AC1 and a request where an administrator is the target
- **When** Imani approves her own request, and an administrator approves a request about herself
- **Then** both are 403 `credential_reset_self_approval`, the rows stay pending, and a refusal row is written; a self-reset request is 403 as today

### REC-20-AC3: password kind forces a new secret before signing
- **Given** an applied `password` request for Marcus
- **When** Marcus signs in, then tries to sign a Part 11 slot before changing the password
- **Then** sign-in answers `password_expired` with a change ticket (must change), a signing attempt answers 403 `signature_credential_reset_pending` and is not counted as a failed attempt, and after Marcus sets a new password `must_change` is false and signing works with both components; no administrator saw the secret or the link

### REC-20-AC4: sole administrator is allowed and flagged; replay and concurrency
- **Given** an organization whose only administrator is Imani, and a signer Marcus
- **When** Imani requests the reset, and separately in the two-administrator case Lee and a third administrator approve the same request at the same instant, and the create is replayed with the same operation id
- **Then** the sole-administrator reset is applied with `flagged_single_admin = true`, the security contact is notified and the row is listed for review; the double approval gives one applied row and one 409 `credential_reset_not_pending`; the replayed create returns the same request, never two pending rows

### REC-20-AC5: tenant isolation with a control
- **Given** Alpha's signer Marcus and Nadia Cole, administrator of organization Bravo
- **When** Nadia lists, creates, approves and cancels credential resets using Alpha ids
- **Then** every call answers 404 with the same body and nothing changes in Alpha; control: Alpha's administrators see and act on the request, and a Bravo request is never in an Alpha approver pool

## Resolution (Run 15 R2)
Resolved in the Run 15 R2 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R2 STOP IDLE); evidence: tests REC20_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
