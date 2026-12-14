---
id: PEN-33
title: "Expiring, scoped external accounts (auditor or surveyor)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R4"
status: Resolved
source: "Module K PEN-33 (Should, Later); CG-27; F6 HG5; HCF-41; grounding K4 PEN-33; decision PK11"
tag: PARTIAL
decisions: ["Addendum D10", "Addendum D14", "Addendum D28", "PK11", "PLT-15"]
owner-overlap: "PLT-15 deactivation, PLT-16 custom roles and site scope, PEN-25 (sign-only accounts share the external_account table, R3), PEN-32 (record-type scope), PLT-48 (support grant, not built), WOM-41 (auditor access expiry was left to this row)"
screens: ["scr-idn-external-list (new thin list)", "scr-idn-external-detail (new thin detail with extend)"]
components: ["app.external_account (new, shared with PEN-25)", "ExternalAccountService (new)", "ExternalAccountExpiryJobs (new Worker job)", "UserService.DeactivateExpiredAsync (new system path)"]
---

# PEN-33 - Expiring, scoped external accounts

## Requirement

Full source text: "**Expiring, scoped external accounts.** An auditor or surveyor account is read-only, has an **expiry date**, and is scoped to sites, record types and a date range. Extension is an audited action on the same account; at expiry the account is deactivated, never deleted (PLT-15). Follows the time-limited grant pattern of PLT-48. Staff-assisted screen share needs no account". Priority: Should (Later). Open question: PK11 (accepted: at most 14 days; extension is an audited action; staff-assisted access is offered first).

## Grounding

Tag: PARTIAL.

- REUSE: the Auditor baseline role (read-only), `role_assignment.effective_to`, deactivated-never-deleted users, per-site scope, API key expiry, intake link expiry. NET-NEW: an account expiry on a person, record-type and date-range scope, scheduled auto-deactivation, an audited extension, the 14-day rule, and the grant flow itself.
- Time-limited role grant: `app.role_assignment.effective_from/effective_to` (M004:212-228), honoured by the evaluator (`ra.EffectiveFrom <= t && (ra.EffectiveTo == null || ra.EffectiveTo > t)`); `AssignRoleRequest` (IdentityContracts.cs:70) carries no end date and `effective_to` is set only on revoke (UserAndRoleServices.cs:325-328).
- Deactivation (PLT-15): `app.app_user.status IN ('invited','active','deactivated')`, `ck_app_user_deactivation_complete` (M004:414); `DeactivateAsync` (UserAndRoleServices.cs:198-218) ends sessions, revokes API keys, audits `user.deactivated`, stamps retention, runs `deactivationListeners`; `ReactivateAsync` :230-240.
- Expiry patterns: `app.api_key.expires_at` NOT NULL with `api_key.max_lifetime_days` 365 (system-seed.json:453, ServiceAccounts.cs:224-236, ends at end of the expiry date in the organization time zone); `app.intake_link.expires_at` (M033:39-48); `app.delegation.ends_on` (M004:291).
- The Worker holds only Program.cs; background work is a static `XJobs` class plus one line in `Hosting/OrganizationJobs.cs` (every cycle, idempotent, e.g. PermitExpiryJobs).

SAF findings for this row:

- SAF-K4-16: PLT-48 is not built; `platform.support_grant` (M004:5-20) is an empty schema for platform operators and has no renewal columns. This row does not build PLT-48. It copies the real patterns (API key expiry, role assignment end date); the shared "grant with expiry" helper does not exist.
- SAF-K4-17: PLT-15 deactivation is a manual action with a mandatory reason and refuses `id == actor.ActorId` and the last administrator. The job needs the reserved SystemActor (TenantProvisioning.cs, a user row deactivated from the start) and a system path with a reason string.
- SAF-K4-18: the only lifetime rule today is `api_key.max_lifetime_days = 365`; the 14-day limit is a new key in `platform.identity_defaults`.
- SAF-K4-19: sites exist as scope; record types and a date range do not (see PEN-32). The baseline Auditor holds export on many areas and `view_costs`, so an external account needs a different, view-only custom role.
- SAF-K4-20: WOM-41's entry says "auditor access expiry is a platform matter (CG-27); not built here". This row builds it.

## Design

Data (D10, RS): one table `app.external_account` in the R4 migration (number assigned at build). PEN-25 (R3) also needs an expiring account kind; the Developer creates the table once in whichever round builds first and the other round adds its kind and columns additively; this entry defines the external auditor kind and the shared columns.

- Columns: `org_id`, `id` (UUIDv7), audit columns, `row_version`; `user_id` FK `(org_id, user_id)` to `app.app_user` (unique live row per user); `account_kind text` CHECK in ('sign_only','external_auditor'); `expires_on date NOT NULL`; `granted_on date NOT NULL` (site-local date in the organization time zone at creation); `role_id` FK; `site_ids uuid[]` (at least one); `record_type_codes text[]` (at least one for the external_auditor kind); `date_from`, `date_to` (record date range, `date_to >= date_from`); `sponsor_user_id` (the administrator who created it); `last_extended_by`, `last_extended_on`, `extension_count integer DEFAULT 0`. `ck_external_account_window` (expires_on > granted_on). Never deleted (no DELETE grant), composite PK `(org_id, id)`, FORCE RLS with `ww_tenant_isolation`, `tg_bump_row_version`, `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys('user_id','account_kind','granted_on')`. Entity partial, `SchemaCatalogExtras` row, retention record type `external_account` (follows user, `follows_column: user_id`; the user retention clock already starts at deactivation).
- New rule key `external_account.max_lifetime_days` in `platform.identity_defaults` (system-seed.json), default 14, accepted range 1 to 14. Raising the ceiling above 14 is a ruling, not a setting (RS).

Service:

- `POST /external-accounts` in one transaction: refuse unless `expires_on - granted_on <= max_lifetime_days`; refuse unless the role is view-only (no verb other than `view`; no export, no `view_costs`, no `view_internal`); create the `app_user` (status invited, invitation by the existing PLT-15 flow), the `external_account` row and one `role_assignment` with `site_scope` of the named sites, `effective_from` now and `effective_to` the end of `expires_on` in the organization time zone (the API key convention). The grant API for ordinary users refuses to add further assignments to a user that has an `external_account` row.
- Access end is layered: the evaluator ignores the assignment after `effective_to` (access stops even if the Worker is down); sign-in refuses an account whose `expires_on` has passed; the Worker job deactivates it.
- Record-type and date scope are enforced through the D14 seam for pack records and for the record packet and record export paths that enumerate the record type catalog. For core areas (work orders, assets, inventory) access follows the role's area grants and the site rule only; narrowing core lists by record type or date is not built (see Deferred).
- Worker: `ExternalAccountExpiryJobs.RunInScopeAsync(scopes, org, ct)`, one line in `OrganizationJobs.cs` (every cycle, idempotent). For each account whose expiry has passed and whose user is not yet deactivated it calls the new `UserService.DeactivateExpiredAsync(userId, reason)` as the reserved SystemActor with reason "Account expired on <expires_on>": ends sessions, revokes API keys, stamps retention, runs deactivation listeners, writes the audit rows. The update is conditioned on the `expires_on` and `row_version` read, so an extension that committed first makes the job skip it.
- `POST /external-accounts/{id}/extend` body `{newExpiresOn, reason}`: the new date must be later than the current one and within `max_lifetime_days` of the extension date; reason required; same account and same user id; if the account was already deactivated by expiry, the same transaction reactivates the user (`user.reactivated`) and moves the assignment end date. No cap on the number of extensions, each audited and listed (RS: counsel may want a cap).
- Ending early uses the existing `POST /users/{id}/deactivate`. Staff-assisted screen share needs no account and is only help text on the screens.

Endpoints: `GET /external-accounts`, `GET /external-accounts/{id}` `users.view`; `POST /external-accounts`, `POST /external-accounts/{id}/extend` `users.administer`.

Audit events (same transaction): `identity.externalaccount.created`, `identity.externalaccount.extended`, `identity.externalaccount.expired`; plus the existing `user.invited`, `user.deactivated`, `user.reactivated`, `role_assignment.granted` which are already in the admin-change highlight list (AuditServices.cs:39). Add the three new names to that list.

Screens: `scr-idn-external-list` (name, kind, sites, record types, expires on, status) and `scr-idn-external-detail` with an Extend action; lazy identity admin children, key `users.view`.

RS: identity, external accounts, roles, audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Priya Nair [SME]: a surveyor account that outlives the visit is the finding in the next audit; the end date must work even when a job is down, hence the layered end.
- Walter Fontaine [SME]: an external auditor must read what was asked for and nothing else, and every extension needs a recorded reason.

## Acceptance

### PEN-33-AC1: Create a scoped external account

- **Given** an administrator on 2026-12-01 (America/Chicago) and role "External Auditor (view only)" holding only view
- **When** they create "Dana Whitfield (State surveyor)" with site Houma, record type "corrective_action", dates 2026-01-01 to 2026-11-30 and expires_on 2026-12-12
- **Then** the user is invited, one external_account row and one role assignment exist with `effective_to` at 2026-12-13 00:00 America/Chicago (06:00 UTC), and `identity.externalaccount.created` is written in the same transaction

### PEN-33-AC2: Fourteen-day limit and read-only (negative)

- **Given** the same administrator on 2026-12-01
- **When** they use expires_on 2026-12-16, and separately a role that holds work_orders.edit
- **Then** the first answers 422 `external_account_lifetime_exceeded` "An external account can last at most 14 days. The latest allowed date is 2026-12-15." (2026-12-15 is accepted) and the second 422 `external_role_not_read_only` "An external account can only hold view access. Remove: work_orders.edit."; no user, account or assignment is created

### PEN-33-AC3: Expiry deactivates, never deletes, and the job is idempotent

- **Given** Dana's account expiring on 2026-12-12 and a Worker cycle at 2026-12-13 06:05 UTC
- **When** the job runs twice
- **Then** the user is deactivated with reason "Account expired on 2026-12-12", sessions ended, `identity.externalaccount.expired` and `user.deactivated` written once each, the user row still exists, sign-in is refused, and the second run changes nothing; before the job ran, requests after 06:00 UTC were already refused by the role end date

### PEN-33-AC4: Extension is audited on the same account

- **Given** Dana's active account on 2026-12-10
- **When** the administrator extends to 2026-12-20 with reason "Surveyor visit moved", and tries 2026-12-30 and a blank reason
- **Then** the first is stored on the same user id with `identity.externalaccount.extended` (old 2026-12-12, new 2026-12-20, reason) and the assignment end moved; 2026-12-30 answers 422 `external_account_lifetime_exceeded` (latest 2026-12-24) and a blank reason 422 `reason_required`; extending after expiry reactivates the same user (`user.reactivated`)

### PEN-33-AC5: Extension and expiry race

- **Given** an account expiring on 2026-12-12 with the job and an extension to 2026-12-14 started in the same second
- **When** either commits first
- **Then** if the extension commits first the job skips the account; if the job commits first the extension reactivates the same user; either way there is one user row, one account row and a consistent audit sequence, and the loser of a `row_version` conflict gets 409 `concurrent_update`

### PEN-33-AC6: Scope isolation with negative controls

- **Given** Dana scoped to site Houma and record type "corrective_action" dated 2026-01-01 to 2026-11-30, a Raceland record, a "safety_incident" record, a corrective action dated 2026-12-05 and one dated 2026-06-10 at Houma, and organization B's administrator
- **When** Dana requests each, and B requests Dana's account id
- **Then** only the Houma 2026-06-10 corrective action returns 200 (negative control); the others answer the same 404 as an unknown id; B gets 404; any write call by Dana is 403

### PEN-33-AC7: Never deleted

- **Given** an expired and deactivated external account
- **When** a DELETE is attempted by the application role
- **Then** it is refused (no DELETE grant, `tg_reject_delete`) and the account and user remain listed with status expired

## Deferred

Record-type and date-range narrowing inside core work order, asset and inventory lists and detail screens is not built in Run 9. Reason: D14 does not rewrite existing hand-coded masks (RS); for core areas the view-only role's area grants and the site rule decide. Scope is fully enforced for pack records, record packets and record exports. Who builds: a later run on a ruling, if a customer needs core narrowing. The support grant for platform staff (PLT-48) is not built; this row does not depend on it.

## Open questions

- PK11 stands. Counsel may want a cap on the number or total span of extensions; none is set.

## Resolution (Run 9 R4)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 971dbe3 (QA, before the code; K624 amendment); code 6fe4849 (M097 and the R4 services, screens, QA repairs K624 ext, K639, K640), 2ac452f (X-Client-Operation-Id from the R4 screens, scope names, K641), 68d7aef (GET /visibility-rules/{id}).
- Suites: unit 2211/2211; structural full 1382/1386 then the 4 fixed (slice 653/653, R4 slice 85/85); integration Run9 760/760, R4 set 149/149 and 138/138 after the E2E fixes, Identity|Qualification 211/211, Assets 131/131, Imports 171/171, WorkOrders 419/419, Grants 171/171, Provisioning 30/30, Scheduling|Readiness 33/33, Isolation 1405/1406 then R9-F1 fixed at cause (K639, 11/11 with the document picker); frontend unit 1950/1950; ng build initial 598.32 kB of 600 kB; E2E run9-r4 first pass 1/3 (two product gaps: missing operation ids, scope names; then a missing GET route) then 3/3 three times, route sweep 2/2 (staff 101/109, operator 10/11, 0 errors), run9-r1..r3 + locations-r4 + assets-r4 15/15; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. People, access, external accounts and visibility are RS for Owner (Gate 5: K526-K531, K625-K641). The orchestrator closes after merge.
- This entry: external_read accounts follow the R3-FIX S1/C scoping rules; the route sweep covers both external account kinds.
