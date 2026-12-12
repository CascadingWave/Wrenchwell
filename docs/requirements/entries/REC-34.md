---
id: REC-34
title: "Periodic test of authenticators"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-34; grounding G2 (REC-34); Addendum PD12"
tag: NET-NEW
decisions: ["PD1", "PD9", "PD12", "Q3"]
owner-overlap: "REC-35 (access review lists lapsed and failed checks), REC-32 (recall of a factor), REC-57 (R4 credential events report), REC-15 (R2, authenticator app is the signing second factor)"
screens: ["account/credential-check", "admin/credential-checks"]
components: ["credential_check (M282)", "CredentialCheckJobs (R3bJob)", "POST /account/credential-check", "GET /credential-checks", "rule keys security.credential_check_interval_days and security.credential_check_grace_days", "notification types credential.check_due and credential.check_lapsed"]
---

# REC-34 - Periodic test of authenticators

## Requirement

**Periodic test of authenticators.** At an administrator-set interval, users with a Part 11 style signing permission are asked to prove they still hold their enrolled second factor. A user who does not is flagged and listed for the administrator. The pack does not test hardware tokens it did not issue. Acceptance (F3): a user whose passkey was removed fails the check and appears on the list; a user who passes shows a dated result. Priority: Should (Pack-1). Source: 21 CFR 11.300(e). Open question: Q3 (whether 11.300(e) reaches authenticator apps and passkeys is for counsel).

## Grounding

Tag: NET-NEW. Source: G2 REC-34, re-verified on main 6bc2978c.

- Building blocks exist: `VerifySecondFactorAsync` (`Modules.Identity/SignatureStepUp.cs:66`, reads only `authenticator_app` factors through `SignInService.VerifyTotpAsync` with a used-time-step guard), `mfa_factor` rows with `active`, `verified_at`, `last_used_at`, and the periodic-job pattern (`Hosting/PeopleAccessR4Registration.cs:39-52`).
- Not found: any "check due" state or possession test outside sign-in. Passkeys have no signing path (PD9).

## Design

- Rule `security.credential_check_interval_days` (0 = off, default) and `security.credential_check_grace_days` (14). `CredentialCheckJobs` runs only with the pack on. For each active person holding a signing permission without a check newer than the interval it inserts one `credential_check` row (unique per user and due date): `pending` with notice `credential.check_due` when an authenticator app is enrolled; `not_testable` (reason `no_authenticator_app`) for passkey-only people; `failed` (reason `no_active_factor`) when the person has no verified factor at all.
- A pending row past its due date becomes `lapsed` once and notifies administrators and the security contact.
- The person completes the check with `POST /account/credential-check {code}` on their own row (replay guard applies). A wrong code is audited without the code, counts against neither sign-in lockout nor signing throttle, and has its own 429 limit.
- The list for administrators feeds the REC-35 snapshot and REC-57.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Security lens (Priya Nair persona): do not test tokens the product did not issue, and say so on the list rather than showing a pass [SME]. Records lens (Walter Fontaine persona): a dated result per person is what an inspector reads [SME]. Whether the source reaches authenticator apps at all is for counsel (Q3).

## Acceptance

### REC-34-AC1: a person who still holds the authenticator passes with a dated result
- **Given** Alpha (synthetic) with the pack on and `security.credential_check_interval_days` 90; Rosalie Vance holds a signing permission and an enrolled authenticator app
- **When** the job runs, Rosalie receives `credential.check_due`, and she submits a valid current code at her account page
- **Then** her row is `passed` with `checked_at` from the database clock and `identity.credentialcheck.passed` is audited; submitting the same code again is refused by the replay guard

### REC-34-AC2: a person who removed their factor fails and is listed; passkey-only is not testable
- **Given** Imani Okoye whose only factor was removed, and Dana Cole with a passkey and no authenticator app
- **When** the job runs
- **Then** Imani's row is `failed` (`no_active_factor`) and appears in `GET /credential-checks?result=failed` for an administrator; Dana's is `not_testable` (`no_authenticator_app`) and is listed as not testable, never as passed; a user without any signing permission has no row

### REC-34-AC3: missed due date lapses once; job is idempotent; isolation holds
- **Given** a pending check for Rosalie 15 days old and Nadia Cole, administrator of organization Bravo
- **When** the job runs twice, and Nadia requests Rosalie's check id and posts a code for it
- **Then** the row is `lapsed` once with one notice per recipient, no second row exists for the same due date, and Nadia gets 404 with nothing written; with the interval unset (0) the job creates no rows

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC34_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
