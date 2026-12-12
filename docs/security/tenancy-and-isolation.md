# Tenancy and isolation

One Wrenchwell installation can hold several organizations (tenants). This file describes how one organization's
records are kept from another's. Isolation is enforced twice: in the database (the floor) and in the application (the
ceiling), so a bug in one layer does not by itself expose another organization's data.

## The tenant key

Every tenant-owned table carries a non-null `org_id` (`docs/podium/stack-rules.md` section 2). A small number of
platform-realm tables (the organization registry, operators, the platform ledger, limits, usage) have no `org_id`;
they are on a reviewed, approved list that a test checks (guard G3 below). Some "dual-scope" tables hold both platform
rows (`org_id` empty) and organization rows; for those, platform rows are shared reference data and no other
organization's rows are visible.

`id` and `org_id` cannot be changed on a tenant row: the trigger function `platform.tg_immutable_keys` raises error
WW003 (`backend/src/Wrenchwell.Data/Migrations/Sql/M001_Foundations.sql`).

## Database floor: row-level security

- Every table with `org_id` has row-level security **enabled and forced** (`ALTER TABLE ... FORCE ROW LEVEL SECURITY`).
  Forced means the table owner is subject to the policies too. The statements are in the generated migration SQL
  (`backend/src/Wrenchwell.Data/Migrations/Sql/M0xx_*.generated.sql`); audit partitions get the same treatment through
  `audit.secure_partition` (`M005_Audit.controls.sql`, `M013_AuditOwnerGuard.sql`).
- The tenant policy (`ww_tenant_isolation`) for the application role is keyed by a per-transaction setting:
  `USING (org_id = NULLIF(current_setting('app.org_id', true), '')::uuid)` with the same `WITH CHECK`, so a row can be
  neither read nor written for any organization other than the one in context.
- **Fail closed.** With no `app.org_id` set, or an empty one (a pooled connection whose transaction has ended), the
  expression is null and no tenant row matches: reads return nothing and inserts are refused (PostgreSQL error 42501).

## Database roles

The application never connects as a superuser. Roles are created by the Tools bootstrap before the first migration
(decision D03; `backend/src/Wrenchwell.Data/Setup/DatabaseSetup.cs`, `M001_Foundations.sql`).

| Role | Used by | Can do | Cannot do |
|---|---|---|---|
| `ww_owner` | Tools (migrations, audit partitions) | Owns the schemas `platform`, `app`, `audit`, `rules`, `reporting` and their tables; runs DDL | Insert into the audit trail (policy `ww_owner_guard ... WITH CHECK (false)`); update, delete or truncate audit rows (trigger WW001); see tenant rows without an organization in context (forced RLS) |
| `ww_app` | API and Worker (tenant work) | Read and write tenant tables for the organization in `app.org_id`, within its grants | Bypass RLS; see other organizations' rows; update, delete or truncate the audit trail; touch audit partitions directly; TRUNCATE, REFERENCES or TRIGGER on any table (guard G5) |
| `ww_operator` | Operator console (`PlatformDbContext`) | Read and write the platform registry tables it is granted (`M002_PlatformRegistry.generated.sql`) | Use the `app`, `audit`, `rules` or `reporting` schemas: it has `USAGE` on `platform` only (`M001_Foundations.sql`) |

A guard (G4) checks that none of the three roles is a superuser or has the BYPASSRLS attribute.

Default privileges for `ww_owner` revoke everything from PUBLIC on new tables, functions and sequences, and the
`public` schema is closed to PUBLIC (`M001_Foundations.sql`).

## Application ceiling: the tenant context

- **Per-request scope.** After authentication, `TenantScopeMiddleware` opens one transaction per request and sets
  `app.org_id` locally to the organization from the session (`backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs`,
  `backend/src/Wrenchwell.Data/AppDbContext.cs` `BeginTenantScopeAsync`). The organization comes only from the
  server-side session, never from a request parameter. The setting is transaction-local (`set_config(..., true)`), so it
  ends with the transaction.
- **Guard before SQL.** `TenantGuardInterceptor` throws `TenantContextRequired` for any command on the tenant data
  context outside a tenant scope, before SQL is sent (`backend/src/Wrenchwell.Data/Interceptors.cs`). The only
  exceptions are explicit pre-authentication registry reads (for example resolving the organization at sign-in and the
  health check).
- **EF global query filter.** The tenant data context also filters every query on `org_id` (`AppDbContext.cs`).
- **Background work.** Workers, tools and operator-triggered tenant effects run through `IUnitOfWork.RunAsync(orgId, ...)`:
  a fresh scope and transaction per organization with `app.org_id` set first; no organization means
  `TenantContextRequired` (`backend/src/Wrenchwell.Hosting/WrenchwellServices.cs`).
- **Cross-organization ids answer 404.** A database refusal (42501) maps to "not found", and a not-found body is the same
  for an absent id and another organization's id (`Pipeline.cs`, `ProblemMiddleware` and `Problems.WriteAsync`).
  Denied attempts by a signed-in user are written to that user's organization's audit trail.

## Structural guards (fail the test run)

`backend/tests/Wrenchwell.Tests.Integration/Isolation/CatalogGuardTests.cs` runs catalog queries against the migrated
database:

| Guard | Fails when |
|---|---|
| G1 | Any table carrying `org_id` (partitions included) lacks enabled **and forced** row-level security |
| G2 | A table with row-level security has no policy |
| G3 | A table without `org_id` is not on the approved list (and the list has no stale entries) |
| G4 | `ww_owner`, `ww_app` or `ww_operator` is a superuser or bypasses RLS |
| G5 | A PUBLIC privilege exists, or `ww_app`/`ww_operator` holds TRUNCATE, REFERENCES or TRIGGER |
| G6 | `ww_app` holds anything but SELECT and INSERT on the audit trail parent, or anything on its partitions |

Each guard has a negative control proving it is not blind (for example NC-1 creates an unisolated probe table and
expects G1 to report it; NC-3 runs the role check against the bootstrap superuser and expects a violation).

## Isolation tests

| Test file | What it proves |
|---|---|
| `backend/tests/Wrenchwell.Tests.Integration/Isolation/RowLevelSecurityTests.cs` | NC-2: a copy of a table without RLS leaks the other organization's rows while the real table does not; NC-4: no context sees zero rows in every `org_id` table and cannot insert; NC-5: inserting for, moving a row to, or updating/deleting another organization's row is refused or affects zero rows; NC-6: audit immutability; NC-8: no unit of work or query runs without an organization; PLT-09 AC3: a pooled connection does not carry one organization's context into the next |
| `backend/tests/Wrenchwell.Tests.Integration/Api/IdentityApiTests.cs` | An administrator of organization A asking for a user of B gets a 404 identical to a random id, and the attempt is audited in A; the same email in two organizations lands each person in their own |
| `backend/tests/Wrenchwell.Tests.Integration/Assets/AssetIsolationTests.cs`, `AssetRecordIsolationTests.cs`, `Imports/ImportIsolationTests.cs`, `Labels/LabelIsolationTests.cs`, `Meters/MeterIsolationTests.cs`, `Isolation/StructureIsolationTests.cs` | Per-module cross-organization read and write through the API and at the database, each with the 404-identical check |
| `backend/tests/Wrenchwell.Tests.Integration/Run2/PasskeyIsolationTests.cs`, `SamlAssertionSeenIsolationTests.cs`, `CustodyRecordIsolationTests.cs` (Run 2) | `app.passkey`, `app.saml_assertion_seen` and `app.custody_record`: another organization's row cannot be read, inserted (42501), updated or deleted, each with a control in the owning organization's context and a negative control on a copy without RLS (passkey, SAML); the catalog shows ENABLE + FORCE, `ww_tenant_isolation` and the designed grants |

## Limits

- Isolation relies on the database roles being used as designed. A person with the PostgreSQL superuser password, or
  with `ww_owner` and the ability to lift forced RLS, can read across organizations. Protect those credentials
  ([encryption-and-secrets.md](encryption-and-secrets.md)).
- Files on the file volume are separated by an organization-id prefix in the key and path confinement
  (`backend/src/Wrenchwell.Modules.Files/FileService.cs`), not by database RLS. File metadata rows are tenant rows
  under RLS; that every read path derives the key only from such a row was not verified for this pack.

## Import batches follow site scope (R6f finding 6, decision D84)

An import batch's detail, row results, source file and error file carry the uploaded data of every site the file touched.
They are visible to the person who uploaded the batch and to people holding `imports.view` on all sites; anyone else gets
the same 404 as a batch that does not exist, and the batch list shows them only their own batches
(`ImportService.LoadVisibleAsync`; test `R6f_F6_*` in `R6fImportScopeTests.cs`). Correction of R6g item 2 (decision D87):
the same rule governs dry run, commit, undo check and undo, checked before anything runs, so a person who cannot open a
batch cannot run or undo it either (`ImportService.LockVisibleAsync`; test `R6g_2_*` in `R6gImportTests.cs`).

## Per-person preferences and quick find (change run UX1, 2026-11-01)

**What was added.** UI Standard v2 rules 9.2, 9.7 and 9.12: a per-person preferences store (`app.person_preference`,
migration M025) for favorites, recent items, saved filters, open menu groups, the narrow-menu choice and view options;
and quick find (`GET /api/v1/search`) over a server search registry (`ISearchProvider`; Run 1 registers assets and
label codes).

**Person-level isolation in the database.** Every tenant scope now sets `app.user_id` next to `app.org_id`
(transaction-local, one `set_config` statement in `AppDbContext.BeginTenantScopeAsync`); it holds the acting person's id
only when the actor is a person of the scope's organization, and `''` for system jobs, service accounts, operators and
sign-in steps. The `ww_person_isolation` policy on `app.person_preference` (FORCE row-level security, `TO ww_app`) matches
both `org_id` and `user_id` in USING and WITH CHECK, so no request, not even an administrator's, can read or write
another person's preferences, and no row is visible without a person. `ww_app` has SELECT, INSERT and UPDATE only (no
DELETE); `ww_operator` has nothing; `ww_owner` owns the table and is used by migrations only. The service also takes
the person from the session only, never from the request.

**Audit without exposing preferences.** Each write is audited as `preference.changed` with the key in `field_name`. Old
and new values are not recorded (fork F19: the audit trail is readable by administrators, so values would reveal another
person's settings), except saved filters, whose names are recorded and never their filter values. Recent items are
audited by key only, so the audit trail is never a viewing log.

**Search returns only what the record page would show.** A provider runs only when the person holds its permission
(assets and label codes: `assets.view`); otherwise its group is absent, never a count. Results use the record page's own
scope: the asset's site must be in the person's `assets.view` site scope (`AssetAccess.SitesAsync`), the tenant by
row-level security. Label codes match the short code, the current tag and historical tags (the scan resolver's codes) under
the same scope. The text is trimmed, 2 to 100 characters (422 otherwise), matched literally (`%`, `_` and `\` are not
wildcards) and never logged (the request log records the route template only). Recent items are stored only when the
person can open the record and are dropped from storage when they no longer can.

**Undo of Mark all read.** `POST /api/v1/notifications/unread` restores only the caller's own notifications among the ids
(others are ignored and counted 0); acknowledged notifications stay read.

**Operators.** No server store (fork F6): the operator console keeps its view options and menu choice in the browser.

**Tests.** `backend/tests/Wrenchwell.Tests.Integration/Usability/` (PreferencesIsolationTests, PreferencesValidationTests,
QuickFindPermissionTests, RecentsTests, NotificationsUndoTests: 92 cases, written first and shown red) and
`Wrenchwell.Tests.Structural/NoDesignAidInAppTests.cs`.

## Run 2 tables (M026 to M028)

| Table | Migration | Row-level security | `ww_app` grants | Notes |
|---|---|---|---|---|
| `app.passkey` | created in M004; M026 adds five columns and a unique index | ENABLE + FORCE, `ww_tenant_isolation` (unchanged by M026) | SELECT, INSERT, UPDATE (no DELETE) | `ux_passkey_credential_global` makes a credential id unique across all organizations, because sign-in looks the credential up before the organization is known; the per-organization constraint stays |
| `app.saml_assertion_seen` | M027 | ENABLE + FORCE, `ww_tenant_isolation` | SELECT, INSERT, DELETE (no UPDATE; `tg_reject_update` also stops the owner) | replay and request-id tracking for SAML; a technical table with no personal data and no retention class, so rows may be deleted after `expires_at` |
| `app.custody_record` | M028 | ENABLE + FORCE, `ww_tenant_isolation` | SELECT, INSERT, UPDATE (no DELETE; `tg_reject_delete` WW002 and `tg_reject_truncate` stop every role) | every foreign key carries `org_id` (asset, site, location, users), so a record cannot point at another organization's asset or person (23503) |

All three are in the isolation step of CI (`FullyQualifiedName~Isolation`, `scripts/ci/steps.txt`), and
`app.custody_record` is also in the structure isolation sweep (`Isolation/StructureIsolationTests.cs`). The catalog
guards G1 to G6 above apply to them like to every other table.

Not yet wired (found 2026-11-02): `SamlSignInService.PurgeExpiredAsync` (`backend/src/Wrenchwell.Modules.Identity/Saml.cs`)
deletes expired `app.saml_assertion_seen` rows, but no job calls it, so rows are kept. This does not weaken replay
protection; the table grows by two rows per SAML sign-in.

## Run 7 CO-R7-15: definer search paths, request purge grants, organization hash key (M077, M078)

| Change | Migration | What it means |
|---|---|---|
| Every SECURITY DEFINER function ends its `search_path` with `pg_temp` | M077 (`ALTER FUNCTION ... SET search_path = pg_catalog, app, pg_temp` on `platform.resolve_intake_link`, `resolve_request_confirm_token`, `resolve_request_status`, `resolve_request_resend`) | No definer can resolve an unqualified name from the caller's temporary schema. Guard: `CO_R7_15_AC8` in `Run7/R2bDeleteGrantTests.cs` lists every definer in `platform`, `app`, `rules`, `reporting` whose search path does not end with `pg_temp` (negative control included) |
| `ww_app` loses DELETE on `app.work_request`, `request_contact`, `request_attachment`, `request_status_history`, `comment`, `contact_mail_outbox` | M077 | A spam request family is purged only through `rules.purge_request_family(uuid[])` (SECURITY DEFINER, owner `ww_owner`, EXECUTE to `ww_app` only). The delete guard (`rules.tg_guard_retention_delete`, WW002) and `tg_request_purge_terminal` still fire on every row. A direct DELETE by `ww_app` answers 42501 |
| Owner policies `ww_owner_purge` (FOR DELETE, the six tables) and `ww_owner_purge_read` (FOR SELECT on `rules.purge_record`, `purge_policy`, `retention_stamp`, `legal_hold`) | M077 | Each is limited to the organization in `app.org_id`. `ww_owner_purge` also requires the row to belong to a request the purge function nominated for the call (`app.purge_request_ids`, transaction-local, cleared before the function returns), so the owner gets no SELECT on the six tables at all: PostgreSQL applies SELECT policies to a DELETE whose WHERE clause reads the table, so the function deletes with unqualified statements and the policy alone chooses the rows |
| DELETE-grant allow-list and owner-policy guard (CSE-26c) | test only | `CO_R7_15_AC5` in `Run7/R2bDeleteGrantTests.cs`: the tables on which `ww_app` holds DELETE must equal a written allow-list with reasons (the six tables above are not on it), and every `ww_owner` policy is either a documented non-tenant predicate or names `app.org_id` |
| `platform.organization.identifier_hash_key` (bytea, 32 random bytes per organization, backfilled) | M078 | The key of the keyed email hash in audit payloads (HMAC-SHA256, 12 hex digits). `ww_app` has no SELECT on the column (its grant on the table is a column list); it reads the CURRENT organization's key only through `platform.org_identifier_hash_key()` (SECURITY DEFINER, `search_path = pg_catalog, pg_temp`, EXECUTE to `ww_app` only). Audit rows written before M078 keep the unsalted prefix (never rewritten). tenant-export does not carry the key; an imported organization gets a new one |
| `ww_operator` SELECT and UPDATE on `platform.organization` become column lists without the key (Orchestrator ruling Q1) | M078 | The operator still reads and writes every other registry column; INSERT stays table-level (the key comes from its default). A column added to `platform.organization` later must be granted to `ww_operator` explicitly |

Limit: the key lives in the same database as the audit trail. It protects exported or copied audit payloads from a
lookup table of guessed addresses; it does not protect against a person who can read `platform.organization` as the
owner or a superuser.
