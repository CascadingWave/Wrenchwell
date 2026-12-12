---
id: PEN-21
title: "Session boundary and step-up (strict default, relaxed per record type)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-21 (CG-16; F3 CG4; REC-15, 16, 17); grounding K3.md PEN-21"
tag: PARTIAL
decisions: ["Addendum D8", "Addendum D10", "Addendum D26", "Run 3 D9 (strict Part 11 behaviour)"]
owner-overlap: "WOM-51 (levels), WOM-25, PLT-13 and PLT-19 (sign-in, timeouts), PEN-14 (level per type, R2), PEN-22, PEN-25"
screens: ["scr-sig-dialog (existing; shows the factors asked)", "scr-sig-stepup (thin settings list and detail)"]
components: ["SignaturePolicy.AuthMethod (extended, stays pure)", "ISignatureStepUp (session state)", "SessionSigningState", "record_type_step_up_setting", "SignInService.IssueSessionAsync"]
---

# PEN-21 - Session boundary and step-up

## Requirement

Full source text: "**Session boundary and step-up.** A **session** is one continuous sign-in with a session identifier. The first signing in a session needs two identification components; later signings need one component re-entered (WOM-51). Single sign-on users meet this by a fresh identity-provider sign-in plus a local second component, or by the provider's own two-factor proof, set per tenant. A strict mode (full ceremony every time) is a setting per record type. **Acceptance:** after the timeout (PLT-19) a signing asks for both components again"

Priority: Must (Run 2). Open question in source: Counsel: what counts as "continuous" in a web app (F3 Q4). Resolved conservatively by ruling D8 (RS): the default stays strict; the relaxed form is a per-record-type setting that is off until set. The counsel question is listed in "Rulings for Scott".

## Grounding

Tag: PARTIAL. REUSE: sessions, idle and absolute timeouts, factor checks, shared-device rules, idempotency. NET-NEW: the "first signing in this session" state, session sign-in method and IdP authentication time, the per-record-type step-up setting, the relaxed rule.

Evidence:
- `app.session` has `id` (the session identifier), `kind staff|shared_device|api`, `started_at`, `last_activity_at`, `idle_expires_at`, `absolute_expires_at`, `ended_at` (`M004_IdentityAndAccess.generated.sql:141-157`); timeouts from `tenant_configuration.session_idle_minutes` and `session_absolute_minutes` (`M006:26-27`), role override (`M004:166`), applied in `SignInService.IssueSessionAsync` (`SignInService.cs:335-337`).
- The signing path reads the session and refuses an ended one: `PolicyOfAsync` (`SignatureService.cs:410-411`, `UnauthenticatedException`); `ActorContext` carries `SessionId` (`Pipeline.cs:141`).
- Factors today: `SignaturePolicy.AuthMethod` (`SignatureContracts.cs:59-66`); Part 11 asks password AND authenticator code at EVERY signing (test `WOM51_AC2_GivenPart11Enabled_WhenSigningTwice_ThenPasswordAndSecondFactorEachTime`, `SignatureTests.cs:130`).
- SSO sessions are issued at `Federation.cs:448` (OIDC) and `Saml.cs:430` (SAML) with no method or IdP time recorded; not found by `auth_time`, `AuthnInstant`, `ForceAuthn`, `amr`, `max_age`.
- Recent-authentication precedent: re-enter the password when the session is older than 10 minutes (v2 addendum line 136).

SAF findings for this row:
- SAF-21a: "later signings need one component" relaxes today's behaviour (two components every time). D8 keeps strict as the default; relaxed is per record type. The Run 3 test and `FactorMessage` (`SignatureService.cs:266-268`) stay valid for the default.
- SAF-21b: the session has no "has signed in this session" state; it is new.
- SAF-21c: SSO users hold a local credential row, so password plus authenticator signing already works; the IdP's own two-factor proof is recorded nowhere.
- SAF-21d: "after the timeout both components again" already holds in strict mode (an ended session forces sign-in and Part 11 asks both every time); in relaxed mode it needs the new state, which starts empty in every new session.

## Design

Data (new migration, number assigned at build; additive):
- `app.session`: add `first_signed_at timestamptz NULL`, `signin_method text NULL CHECK (signin_method IN ('password','passkey','sso_oidc','sso_saml','badge'))`, `idp_authenticated_at timestamptz NULL`, `idp_auth_context text NULL` (OIDC `amr` or SAML authentication context class, stored as received). `signin_method` and the IdP fields are set in `IssueSessionAsync` (`SignInService.cs` near `:335`; Federation and Saml callers pass them). A trigger `tg_session_first_signed_once` refuses changing `first_signed_at` once set (WW001).
- `app.identity_provider`: add `trusts_idp_second_factor boolean NOT NULL DEFAULT false` (per tenant: accept the provider's own two-factor proof).
- `app.record_type_step_up_setting`: `org_id`, `id`, `record_type_id`, `step_up_mode text CHECK IN ('strict','session_relaxed')`, `status text CHECK IN ('draft','approved','superseded','withdrawn')`, `effective_from date`, `reason text`, `approved_by`, `approved_at`, audit columns. FORCE RLS, no DELETE, frozen once approved. No row means strict. RS: a change to relaxed needs a second administrator (`IApprovalPolicy.EnsureSeparateApprover`, the CO-R7-3 pattern); the drafter cannot approve. Only record types whose signatures live in `app.record_signature` may be set to `session_relaxed` (422 `step_up_mode_not_supported` for work orders, requests and comments, so the sealed `app.signature` CHECKs are not widened). Rule key `signature.sso_fresh_minutes` (default 5) in rule set `workorders.signature`.
- `app.record_signature.auth_method` accepts two added values `credential_in_session` and `second_factor_in_session` (used only by the relaxed rule); its Part 11 CHECK allows those two only when the session already has `first_signed_at`.

Rule (pure function `SignaturePolicy.AuthMethod` extended with `stepUpMode`, `sessionFirstSigned`, `sessionKind`, `signOnly`, `ssoFacts`; state table in the functional spec section 3):
- Default (no setting, or `strict`): unchanged. Part 11 asks password and authenticator code at every signing.
- `session_relaxed` and level part11: first signing in the session asks both; later signings in the same session ask one re-entered component (password or the current authenticator code, never session confirm alone). Never relaxed on a shared-device session and never for a sign-only account (PEN-25); those stay full every time.
- SSO session, relaxed type, first signing: accepted if `idp_authenticated_at` is within `signature.sso_fresh_minutes` plus a local second component, or if the tenant trusts the IdP second factor and `idp_auth_context` shows a multi-factor context. Missing or stale IdP time means strict; the IdP re-authentication round trip (ForceAuthn or `max_age`) is not built (see Deferred).
- After a successful signing the service sets `first_signed_at` (conditional update `WHERE first_signed_at IS NULL`) in the signing transaction, holding `SELECT ... FOR UPDATE` on the session row while it decides, so two parallel signings in a new session cannot both claim the first.
- `record_signature.session_id` stores the session identifier; the audit row carries it already (`ActorContext.SessionId`).

Endpoints: `GET /signature-policy` (existing, `work_orders.view` as built) returns additive fields `stepUpMode`, `firstInSession`, `componentsRequired` so the dialog asks the right fields. Settings: `GET /signing/step-up-settings` (`records.view`), `POST /signing/step-up-settings` draft (`records.administer`), `POST /signing/step-up-settings/{id}/approve` (`records.administer`, different person), `POST /signing/step-up-settings/{id}/withdraw` (`records.administer`).
Audit events: `records.stepupsetting.drafted`, `records.stepupsetting.approved`, `records.stepupsetting.withdrawn`; the signature events carry `sessionId`, `authMethod`, `firstInSession`. Retention: the setting table is reference data (exemption row). Screen: `scr-sig-stepup` thin list and detail with a draft banner like the closeout settings tab. RS: identity, signatures, audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: strict is the safe default; an auditor asks why a second signing took one password, so the relaxed mode must name its approver [INF].
- Priya Nair [SME]: record how the person signed in (method, IdP time) so an SSO signing can be explained later [INF].
- Rosalie Thibodeaux [SME]: two components at every signing costs a technician time on a long checklist; that is the reason relaxed exists, but it stays off until someone accountable sets it [INF].

## Acceptance

### PEN-21-AC1: strict default is unchanged
- **Given** the Regulated records pack on, level Part 11, no step-up setting row for `test_pack.corrective_action`, and Dana signed in at 08:00 America/Chicago
- **When** Dana signs slot 1 at 09:30 and slot 1 of a second record at 09:40, in the same session
- **Then** each signing required password and authenticator code, both stored `auth_method = credential_and_second_factor`, and `first_signed_at` is set at 09:30 and not changed at 09:40

### PEN-21-AC2: relaxed per type, one component later
- **Given** an approved setting `session_relaxed` for `test_pack.corrective_action` from 2026-11-16, and a new personal-device session started 08:00
- **When** Dana signs at 09:30 with password only, then with password and code, then at 09:40 with password only
- **Then** the first attempt is refused `signature_factor_required` (the first signing needs two components), the second succeeds, the third succeeds with `auth_method = credential_in_session` and the same `session_id`; a signing with no re-entered component (session confirm only) is refused

### PEN-21-AC3: after the timeout both components again
- **Given** AC2 and `session_idle_minutes = 30`, last activity 09:40
- **When** Dana signs at 10:15 with the old session, then signs in again and signs at 10:20
- **Then** the old session answers 401 (ended by the idle timeout), the new session has `first_signed_at` NULL, and the 10:20 signing requires both components

### PEN-21-AC4: relaxed never applies on shared device or sign-only
- **Given** a relaxed type, a `shared_device` session, and a sign-only account (PEN-25)
- **When** each signs a second time in its session with one component
- **Then** both are refused `signature_factor_required`; the strict rule applies

### PEN-21-AC5: single sign-on (relaxed type)
- **Given** an OIDC session with `idp_authenticated_at` 09:28 and `signin_method = sso_oidc`, an authenticator code, and the window of 5 minutes
- **When** the user signs at 09:30, and again as a second user whose `idp_authenticated_at` is 09:10
- **Then** the first signing is accepted, the second is refused `signature_factor_required` unless the tenant has `trusts_idp_second_factor` and an `amr` of a multi-factor context, in which case it is accepted; a user with neither is told to use the local password and code

### PEN-21-AC6: relaxing needs a second administrator
- **Given** administrator A drafts `session_relaxed` for a type
- **When** A approves it, then administrator B approves it, and a work order type is drafted
- **Then** A is refused 403, B succeeds and `records.stepupsetting.approved` is written, signing stays strict until `effective_from`, and the work order type is refused 422 `step_up_mode_not_supported`

### PEN-21-AC7: tenant isolation with a negative control
- **Given** organization A with a relaxed setting and organization B without one
- **When** a user of B signs a record of B twice in a session, and asks for A's setting id
- **Then** B stays strict, A's setting id answers 404 and B sees none of A's rows; the A user sees the A setting (negative control)

### PEN-21-AC8: concurrency, the first signing of a new session
- **Given** a relaxed type and a new session with `first_signed_at` NULL, and two parallel signings, one with two components and one with one component
- **When** they are submitted together, repeated 20 times
- **Then** the session row lock serializes them; the one-component request succeeds only when the two-component request committed first; `first_signed_at` is stamped exactly once

## Deferred

The identity-provider re-authentication round trip (forcing a fresh sign-in at the IdP at signing time, ForceAuthn or `max_age`) is not built. Reason: it needs a redirect and return flow in both federation paths and is only useful in relaxed mode; the local password and authenticator code fallback works for every SSO user. Builder: a later run, after counsel answers F3 Q4.

## Out of scope here

Work order, request and comment signatures stay strict (their CHECKs are sealed). A device-attested component (Run 8, PEN-22).

## Open questions

- Counsel: what counts as "continuous" (F3 Q4). Conservative ruling D8 applies meanwhile.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Scott (Gate 5). The orchestrator closes after merge.
