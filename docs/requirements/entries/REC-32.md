---
id: REC-32
title: "Loss management and deauthorization"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-32; grounding G2 (REC-32); Addendum PD10, PD12"
tag: PARTIAL
decisions: ["PD1", "PD10", "PD12", "D8"]
owner-overlap: "REC-20 (R2, controlled reset uses the same workflow), REC-31 (recall), REC-33 (signing unlock), REC-35 (access review lists flagged requests), REC-19/21 (R2 actor refusals)"
screens: ["admin/credential-requests", "admin/credential-requests/:id", "account/security"]
components: ["credential_reset_request (M280)", "CredentialRequestService (POST /credential-requests, approve, reject, withdraw)", "IApprovalPolicy.EnsureSeparateApprover", "MfaService.ResetCoreAsync", "SessionService.EndAllAsync", "notification type credential.recalled"]
---

# REC-32 - Loss management and deauthorization

## Requirement

**Loss management.** An administrator, or the user with recovery codes, can deauthorize a lost, stolen or possibly compromised password, authenticator, passkey or recovery code at once. All sessions of that user end. A replacement is issued under controls: second administrator approval where one exists, a temporary secret that must be changed at first use, and an audit row. Acceptance (F3): after deauthorization the old authenticator cannot sign; a temporary replacement cannot sign until the user has set a permanent secret. Priority: Must (Pack-1). Source: 21 CFR 11.300(c); PLT-13; PLT-62.

## Grounding

Tag: PARTIAL. Source: G2 REC-32, re-verified on main 6bc2978c.

- Administrator MFA reset deactivates all factors, voids unused recovery codes and ends all sessions, with no second administrator (`Modules.Identity/MfaAndSessions.cs:105-115`; route `Api/Endpoints/IdentityEndpoints.cs:217-221`). A user removes one of their own factors unless it is the last (`RemoveOwnFactorAsync` :93-103), which ends no session.
- Missing: per-factor deauthorization by an administrator, password recall, a controlled replacement, a second-person step (`IApprovalPolicy.EnsureSeparateApprover`, `Config.Contracts/ConfigContracts.cs:44`, exists for other approvals). `must_change` is never read. Notice type `mfa_reset` exists and is never sent.
- Break-glass unlock clears sign-in lockout only (`Hosting/BreakGlass.cs:14-24`).

## Design

- Table `app.credential_reset_request` (M280, this round owns it; REC-20 in R2 consumes it). Kinds: `password_recall`, `second_factor_reset`, `factor_deauthorize`, `recovery_codes_void`, `signing_unlock`.
- Signer targets need a second administrator where one exists; the database CHECK enforces two people unless `single_administrator` is true (sole administrator proceeds, flagged, listed in REC-35). A person cannot target themself (a sole administrator who lost a factor uses break-glass unlock).
- No temporary secret exists (PD12: no administrator knows or sets a secret): recall replaces the verifier with an unknown value, sets `must_change`, ends all sessions and emails a reset link; the person sets the permanent secret themself. This departs from the literal F6 text and goes to Owner.
- With the pack on, the old direct mfa-reset route answers 409 `credential_request_required`. Own-factor removal ends the person's other sessions.
- Non-person actors (rule, import, sync, API key, service account, AI) are refused with an audit row; no approval queue other than this two-person request.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Security lens (Priya Nair persona): an administrator must not be able to impersonate, so no administrator may know a secret and a signer's recall needs a second person [SME]. Field lens (Rosalie Thibodeaux persona): a lost phone at shift start must not strand a signer for a day; the second administrator should be reachable from the notice [SME].

## Acceptance

### REC-32-AC1: second administrator recalls a signer's authenticator and the old one cannot sign
- **Given** Alpha (synthetic) with the pack on, Rosalie Vance holding `pack_records.sign` with an authenticator app, administrators Priya Raman and Walter Boyd
- **When** Priya requests `second_factor_reset` for Rosalie with reason "Phone lost on the dock", Walter approves
- **Then** the request is `applied`, Rosalie's factors are inactive and unused recovery codes voided, every session of hers ended (`app.session` shows none open), the old authenticator code at a signing prompt is refused, and `identity.credentialreset.requested`, `.approved`, `.applied` are audited

### REC-32-AC2: replacement cannot sign until a permanent secret is set
- **Given** the recall above for `password_recall` on Rosalie
- **When** Rosalie follows the emailed reset link, and before she completes it tries to sign with any value
- **Then** the signing is refused `signature_credential_reset_pending`; after she sets a permanent password `must_change` is false and she can enrol a new authenticator and sign; no response, log or audit row contains a secret

### REC-32-AC3: one person cannot approve their own request; sole administrator is flagged (negative control)
- **Given** Priya's pending request, and separately an organization Delta whose only administrator is Omar Reyes with a technician signer
- **When** Priya approves her own request, and Omar requests a recall for his technician
- **Then** Priya's approval is refused 403 `separate_approver_required` and the row stays pending; Omar's request applies at once with `single_administrator` true and the audit row carries the flag; a request targeting oneself is 422 `credential_self_target`

### REC-32-AC4: tenant isolation and non-person actors
- **Given** Nadia Cole, administrator of organization Bravo, an API key and an automation rule acting for Alpha
- **When** Nadia posts a request and an approval with Alpha's user and request ids, and the API key and the rule each post a request
- **Then** Nadia gets 404 and no row exists in either organization; the key and the rule are refused 403 with `identity.credentialreset.refused` written in its own transaction carrying the actor kind; control: Priya reads her own request, 200

### REC-32-AC5: two administrators race on one request
- **Given** a pending `factor_deauthorize` request and administrators Walter and Hana Ito
- **When** both approve at the same instant, 20 times over fresh requests
- **Then** exactly one approval applies per request, the other answers 409 `request_not_pending`, the factor is deauthorized once, and one `identity.credentialreset.applied` row exists per request

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC32_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
