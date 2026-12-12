---
id: PEN-25
title: "Signable documents that are not work orders; sign-only accounts with expiry"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R3"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md PEN-25 (CG-19; F5 CG10; REF-46, 53, 57; REC-52); grounding K3.md PEN-25"
tag: PARTIAL
decisions: ["PK4", "Addendum D6", "Addendum D7", "Addendum D10", "Addendum D9", "Addendum D28", "Addendum D29"]
owner-overlap: "PEN-13 and PEN-14 (record types and level, R2), PEN-19, PEN-20, PEN-21, PEN-23, PEN-24, PEN-27, PEN-28, PLT-15 (deactivation), PEN-33 (external accounts follow the same expiry job)"
screens: ["scr-sign-only-list", "scr-sign-only-detail (invite, extend, deactivate)"]
components: ["RecordSignatureService", "SigningCore", "record_signature", "record_slot_assignment", "sign_only_account", "SignOnlyAccountService", "SignOnlyExpiryJobs", "baseline role Sign only"]
---

# PEN-25 - Signable documents that are not work orders

## Requirement

Full source text: "**Signable documents that are not work orders.** A pack record or document (extension request, plan, statement) can carry signature slots. A slot can be given to a named person who has no ordinary account through a **sign-only account**: limited role, expiry date, step-up on every signing (PEN-21), deactivated at expiry (PLT-15). No anonymous signing links. Workaround: paper signature attached to the record"

Priority: Should (Run 2). Open question in source: PK4 (settled: a sign-only account created by an admin, with expiry and step-up on every signing; no anonymous signing links).

## Grounding

Tag: PARTIAL. REUSE: invitations with one-time codes, role assignment expiry (`effective_to`), deactivation without delete, the job pattern. NET-NEW: a signature table for non-work-order subjects, the sign-only account type, expiry-driven deactivation, per-signing step-up for such accounts.

Evidence:
- Invitations: `app.invitation` with `expires_at` and `status` (`M004:44-60`); `UserService.InviteAsync` (`UserAndRoleServices.cs:106-162`, TTL at `:152`); one-time codes `OneTimeCodes.cs`, `Crypto.cs`.
- `app.role_assignment.effective_to` (`M004:219`) is honoured by access checks (`UserAndRoleServices.cs:55`, `:82`); deactivation never deletes (`app.app_user.status`, `IUserDeactivationListener`, `UserLifecycle.cs`).
- `app.signature.work_order_id uuid NOT NULL` with FK to `app.work_order` (`M038:92`), subject CHECK of work order subjects (`M042:229-230`); inserts are sealed with the order (`tg_work_order_child_sealed`, `M038:104-105`).
- Not found by `contractor`, `guest`, `external_user`, `sign_only`, `account_type`, `expires_on`, `valid_until`: no account expiry, no job that deactivates a user when a role assignment ends.
- Job pattern `PermitExpiryJobs` (`Wrenchwell.Hosting/WorkRegistration.cs:77`).

SAF findings for this row:
- SAF-25a: K says "deactivated at expiry (PLT-15)"; PLT-15 only requires deactivation to be logged and never a delete. A scheduled job is new.
- SAF-25b: `app.signature` cannot carry a non-work-order subject without relaxing a NOT NULL on an S2 table, so signatures on pack records go to the new `app.record_signature` (D6). The close-seal triggers (M030, M044) key on `work_order_id` and do not apply; this table has its own freeze.
- SAF-25c: `PreVerifyAsync` and `SignForCloseoutAsync` take a `WorkOrder`; the factor and throttle logic (`SignatureService.cs:160-182`) is subject-agnostic and is extracted into `SigningCore`.

## Design

Data (new migration, number assigned at build; additive; this round creates `app.record_signature` and the tables below; `app.pack_record` comes from round R2):
- `app.record_signature` (D6, D7): `org_id`, `id`, `subject_kind text CHECK IN ('pack_record','certification')`, `pack_record_id` and `certification_id` (nullable composite FKs; CHECK exactly the one matching `subject_kind` is set; the same pattern as the D4 clock subject), generated `subject_id` (COALESCE of the two), `record_type_code`, `slot_no`, `slot_rule_id` (FK `app.signature_slot_rule`), `signer_user_id` (composite FK `app.app_user`), `signer_actor_kind` CHECK `'user'` (PEN-24), `signer_name`, `signer_role` (the five roles), `meaning_id`, `meaning_label`, `level`, `auth_method`, `device_class`, `session_id`, `signed_at`, `occurred_at`, `client_time`, `device_id`, `captured_offline`, `record_version`, `hash_alg`, `record_hash`, `signed_content`, `override_reason`, `override_exclusions text[]`, audit columns. Unique `(org_id, subject_kind, subject_id, slot_no, signer_user_id)`. FORCE RLS, no DELETE grant, `tg_record_signature_frozen` refuses every UPDATE (WW001), `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys`. If round R2 already created a shell of this table, this migration adds the missing columns additively instead; either way one table.
- `app.record_slot_assignment`: `org_id`, `id`, `pack_record_id` (composite FK), `slot_no`, `assigned_user_id` (composite FK), `assigned_by`, `withdrawn_at NULL`, `withdrawn_by`, `reason`. A slot can be given to a named person; for a group slot (PEN-27) it is the roster. Unique on `(org_id, pack_record_id, slot_no, assigned_user_id) WHERE withdrawn_at IS NULL`. Join row of a registered parent (table exemption), no DELETE (withdraw instead).
- `app.sign_only_account`: `org_id`, `id`, `user_id` (composite FK `app.app_user`, unique), `slot_rule_id` NULL, `expires_at timestamptz NOT NULL CHECK (expires_at > created_at)`, `status text CHECK IN ('active','expired','deactivated')`, `extended_count integer DEFAULT 0`, `last_extension_reason`, `deactivated_at`, `deactivated_reason`, audit columns. No DELETE grant. Expiry per template: `signature_slot_rule.sign_only_max_days` (PEN-20) caps `expires_at` at creation and at every extension; NULL means a sign-only account cannot be made for that slot (422 `sign_only_not_allowed_for_slot`).
- Baseline role "Sign only" (permissions `records.view` and `records.sign` only), seeded through `TenantProvisioning` `Definitions` and `TenantBaselineUpgrades` for existing organizations. The role assignment is created with `effective_to = expires_at`, so access stops at expiry even if the job is late.
- Retention record types: `record_signature` (event created, purge false, regulated), `sign_only_account` (event deactivated, purge false). Table exemption rows for `record_slot_assignment` (join row of a registered parent).

Service and jobs:
- `RecordSignatureService.SignAsync(recordId, request)`: runs `SigningCore` (guard, session, throttle, attestation PEN-23, slot order PEN-20, separation PEN-26, step-up PEN-21), locks the `app.pack_record` row `FOR UPDATE`, checks `request.recordVersion = pack_record.row_version` (409 `record_version_changed`, "The record changed since you opened it."), refuses a closed regulated record for a slot not defined after closing (409 `signature_record_not_signable`), builds the canonical content, stores hash and content (PEN-19), fills the slot, writes audit and notices, all in one transaction. Level comes from the PEN-14 resolver (round R2) for the record type.
- Sign-only rules: the account exists as a normal `app.app_user` plus `sign_only_account`; created by an administrator through the existing invitation (one-time code, mandatory authenticator enrolment before the first signing); step-up on EVERY signing (password and code, never relaxed, whatever the record type says); sees only records where it holds an open slot assignment (any other record id answers 404); a signing after `expires_at` is refused 403 `signature_account_expired` even if the job has not run yet. No anonymous links: every route requires a session (structural test: no `/records/*` route is `Public`).
- `SignOnlyExpiryJobs.RunInScopeAsync(scopes, org, ct)` registered in `OrganizationJobs.cs` (one unit per organization, idempotent each cycle): for each active account with `expires_at <= now()`, in its own transaction set `status = 'expired'`, deactivate the user through `UserService` with reason `sign_only_expired` (never a delete, open sessions ended, actor SystemJob), write audit. A second run changes nothing. Extension (`POST .../extend`) is an audited action on the same account within the template cap and only while the account is `active`; an expired account is never reactivated (422 `sign_only_expired`), a new account is made instead.
- Endpoints (permission area.verb): `POST /records/{recordId}/signatures` (`records.sign`, `.RequiresOperationId()`), `GET /records/{recordId}/signatures` (`records.view`), `GET /records/{recordId}/signature-slots` (`records.view`), `POST /records/{recordId}/slot-assignments` (`records.edit`), `POST /records/{recordId}/slot-assignments/{id}/withdraw` (`records.edit`), `POST /sign-only-accounts` (`users.administer`), `GET /sign-only-accounts` and `GET /sign-only-accounts/{id}` (`users.view`), `POST /sign-only-accounts/{id}/extend` and `/deactivate` (`users.administer`).
- Audit events: `records.signature.signed`, `records.signature.attempt_failed`, `records.signature.refused`, `records.slotassignment.assigned`, `records.slotassignment.withdrawn`, `identity.signonlyaccount.created`, `.extended`, `.expired`, `.deactivated`. RS: signatures, roles, identity, audit, external accounts. Screens: `scr-sign-only-list` and `scr-sign-only-detail` on the existing list and detail pattern, permission `users.administer`; the signing dialog `scr-sig-dialog` is reused with the slot shown.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a signature from a company official who has no login must still be tied to a named person with an expiry; an open link is not a person [INF].
- Priya Nair [SME]: the expiry must not depend on a job alone; the role assignment end date is the second lock [INF].
- Terrence Boudreaux [SME]: contractors and outside inspectors sign once; a short life and a clear end are what the shop wants [INF, U].

## Acceptance

### PEN-25-AC1: a pack record carries slots and is signed by a named sign-only person
- **Given** a record of `test_pack.extension_request` (slot 1 Requester, slot 2 Company official with `sign_only_max_days = 7`), site "Houma Plant" (America/Chicago)
- **When** an administrator creates a sign-only account for Jordan Rey, expiry 2026-11-20T17:00-06:00, assigns slot 2 to Jordan, the requester signs slot 1 on 2026-11-16 at 09:30, and Jordan signs slot 2 with password and authenticator code on 2026-11-17 at 14:05
- **Then** the record shows both signatures with printed names, meanings, times, version and hash; Jordan's session could see only that record; a second signing by Jordan in the same session asks for both components again

### PEN-25-AC2: the expiry job deactivates and never deletes
- **Given** Jordan's account expiring 2026-11-20T17:00-06:00
- **When** the job runs at 17:05 and again at 17:10
- **Then** the account is `expired`, the user is `deactivated` with reason `sign_only_expired`, open sessions are ended, the rows still exist, the second run changes nothing, and `identity.signonlyaccount.expired` was written once

### PEN-25-AC3: refused cases
- **Given** the account of AC1
- **When** Jordan signs at 17:02 on 2026-11-20 before the job ran, an expiry of 2026-12-05 is requested (more than 7 days), an unauthenticated caller posts a signing request, and Jordan opens a record he holds no slot on
- **Then** the results are 403 `signature_account_expired`, 422 `sign_only_expiry_too_long`, 401, and the same 404 as for a random id; nothing is stored in any case

### PEN-25-AC4: extension is an audited action on the same account
- **Given** an active account with expiry 2026-11-20T17:00-06:00 and a 7-day cap
- **When** an administrator extends to 2026-11-24T17:00-06:00 with a reason on 2026-11-19, and tries again after expiry
- **Then** the same account id now expires on 2026-11-24 with `extended_count = 1` and `identity.signonlyaccount.extended` carries old and new dates and the reason; the extension after expiry is refused 422 `sign_only_expired`

### PEN-25-AC5: tenant isolation with a negative control
- **Given** a record, a slot assignment and a sign-only account in organization A
- **When** an administrator and a sign-only user of organization B read, assign, sign or extend using A's ids
- **Then** every call answers the same 404, no row is created or changed in A, and the A administrator reads them (negative control); B's job run deactivates only B's accounts

### PEN-25-AC6: record version and concurrency
- **Given** a record at version 6 and two parallel signings of slot 1 by the same person with different operation ids, and a signer who opened version 5
- **When** the requests are submitted together, and the stale one is sent
- **Then** exactly one signature exists (the second gets 409 `signature_already_signed`), the stale request gets 409 `record_version_changed`, a replay with the same operation id returns the stored signature, and the signature stores `record_version = 6`

### PEN-25-AC7: audit in the same transaction
- **Given** AC1
- **When** the signing is stored and the account is created and expired
- **Then** each action wrote its `records.signature.signed` or `identity.signonlyaccount.*` row in the same transaction (a forced failure of the audit write rolls the signing back), with ids and no passwords or codes

## Out of scope here

Anonymous signing links (never). Paper signature workaround stays as is. Expiring reminders (no new reminder item type). External read-only accounts for auditors are PEN-33 (round R4) and reuse the same job.

## Open questions

- None; PK4 and D10 settle the form. There is no grace period: an expired account cannot be extended or reactivated.

## Resolution (Run 9 R3)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 586a0d9 (QA, before the code; K524 amendment) and 66849da (slot view); code eddc744 (M095 and the R3 services), 317c26b (test repairs, K604), 66849da (screens, K616, K617), ebc8a6c (slot view, pack-record signing policy), the spec-fix commit after it (K618).
- Suites: unit 2211/2211; structural full 1312/1312; integration Run9 602/602, signature/closeout/addenda/verification/records/notification 432/433 (the red is the pre-existing time-of-day dependent Run 7 test CO_R7_3_AC2, finding R9-F10), identity/session/federation/isolation/grants/provisioning 1676/1677 (R9-F1); frontend unit 1895/1895; E2E run9-r3 3/3 three times (first pass 2/3 on a spec defect), run9-r2 4/4, run9-r1 3/3, config-r3 3/3, route sweep 2/2, sign and closeout chains 16/16; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Signature and identity behaviour is RS for Scott (Gate 5). The orchestrator closes after merge.
