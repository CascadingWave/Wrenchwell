---
id: PEN-50
title: "Release evidence (release record and install self-check)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R7"
status: Resolved
source: "Module K PEN-50 (Should, Run 2); CG-42; F3 CG12; REC-43, 44, 45; grounding K6 section PEN-50"
tag: PARTIAL
decisions: ["Addendum D23", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "PLT-05 About screen (Closed), PLT-07 security documentation pack, PLT-06 job monitor, PEN-51 clock health (shares the About area), REC-12 audit chain verify, release gate scripts"
screens: ["frontend about (features/notifications/about.ts)"]
components: []
---

# PEN-50 - Release evidence (release record and install self-check)

## Requirement

Full source text: "**Release evidence.** The product keeps a **release record** (version, date, change list, migration list) and runs an **install self-check** after install and upgrade, with the result stored. Extends the About screen (PLT-05) and the security pack (PLT-07)". Priority Should (Run 2). Source rows CG-42; F3 CG12; REC-43, 44, 45. Decision: none.

## Grounding

Tag: PARTIAL. REUSE: the About service and screen, `platform.installation_profile`, `platform.upgrade_record` (operator side), the audit chain verifier, the release gate and migration list tools. NET-NEW: a tenant-readable release record with change list and migration list, a stored self-check result, and the upgrade facts on About.

- `AboutService` (`Wrenchwell.Modules.Operations/AboutAndDiagnostics.cs` ~l.50-80) returns `AboutView(ProductVersion, Build, Licensee, Mode, InstalledAt, ...)`; routes `GET /about`, `/about/notices` at `NotificationEndpoints.cs:80-81` (`.SignedIn()`); frontend `features/notifications/about.ts`; entry PLT-05 (Closed; AC1 "no licence key, expiry or activation field").
- `platform.installation_profile` (M002 l.23; singleton) and `platform.upgrade_record` (M002 l.218-233: `from_version, to_version, started_at, finished_at, backup_record_id, outcome, performed_by, notes`), written by `scripts/ops/upgrade.sh:251` through `Wrenchwell.Tools ops-record`; the listing is operator-only (`OpsRegisterService`, `OperatorEndpoints.cs:136`).
- Existing self-check pieces: `tools audit-verify` (`upgrade.sh:248`, `OpsCommands.cs:156-186`, console only), `scripts/ops/preflight.sh`, `release-gate.sh`, `Wrenchwell.Tools migrations`.
- Release notes are hand-written (`docs/release/ReleaseNotes_1.0_core.md`); no machine record. Not found by `release_record`, `ReleaseRecord`, `change_list`, `self_check`, `install_check` anywhere.

SAF findings for this row:
- SAF-50a: the K text says the row extends "the security pack (PLT-07)". PLT-07 is a documentation pack (data flows, ports, dependencies), not code; there is no PLT-07 table. The PLT-07 document gets a pointer to the release record and the self-check; no code extends it.
- SAF-50b: the migration list is derivable at build time from the `[Migration("...")]` attributes in `Wrenchwell.Data/Migrations/Migrations.cs`; `release-gate.sh` step 3 already compares lists.
- SAF-50c: the upgrade log is platform-schema and operator-only; About is tenant scoped (`AboutService` takes `AppDbContext`). A tenant-readable path is needed: this row copies the upgrade facts into the tenant release record.
- SAF-50d: REC-44 names "permission smoke tests" and "pack content signature (PLT-37)"; neither exists (no signature on `PackContentVersion`). The self-check lists only checks that exist; a pack content signature check is reported as `not_available`, never as passed.

## Design

Ruling D23: a release record shown on About with a stored install self-check result; tenant-visible.

- Build resource: `release-record.json` embedded in `Wrenchwell.Api` and `Wrenchwell.Worker` (like `licence-register.md`): `version`, `released_on` (date), `build`, `change_list[]` (`id`, `summary`; fed from the release notes source file at build) and `migration_list[]` (migration ids from `Migrations.cs`). A structural test proves `migration_list` equals the set of `[Migration]` ids and that the build resource has the same version as the assembly informational version.
- Tables (one new migration, number assigned at build; both follow the `M080_ReportExportRequest` recipe: composite PK `(org_id, id)`, UUIDv7 CHECK, FORCE RLS `ww_tenant_isolation`, no DELETE grant, `tg_reject_delete`, `tg_immutable_keys`, index on every FK):
  - `app.release_record`: `version`, `released_on`, `build`, `change_list jsonb`, `migration_list jsonb`, `previous_version`, `upgrade_outcome` (`succeeded`, `failed`, `rolled_back`, null at first install), `upgrade_performed_at`, `source` (`install`, `upgrade`), unique `(org_id, version)` (`ux_release_record_version`).
  - `app.install_check_result`: `release_record_id` (FK with org_id), `run_at`, `trigger` (`install`, `upgrade`, `manual`), `run_by` (user or null for the Worker), `outcome` (`pass`, `warn`, `fail`, `error`), `checks jsonb` (array of `{code, outcome, detail}`).
- Worker job `ReleaseRecordJobs` (static class in `Wrenchwell.Hosting`, one line in `OrganizationJobs.RunCycleAsync`): when `installation_profile.product_version` differs from the newest `release_record.version` of the organization, it writes the release record from the build resource and, through `IUpgradeLogReader` (new, in `Wrenchwell.Modules.Platform.Contracts`, reads `platform.upgrade_record` in operator context), copies the matching upgrade facts; then runs the self-check with `trigger: upgrade` (or `install` when no earlier record exists). Idempotent: the unique key makes a second run or a second Worker a no-op.
- Self-check checks (each a named code): `audit_chain` (`IAuditChainVerifier`, the same verifier as `audit-verify`), `migrations_applied` (database migration history equals `migration_list`; read through a new read-only function `platform.migration_ids()` with `SECURITY DEFINER SET search_path = pg_catalog, platform, pg_temp`, granted to `ww_app`), `rls_forced` (the catalog guard queries G1 to G3 over `pg_class` and `pg_policy`, read only), `key_ring_protected` (`KeyRingProtectionStatus`), `clock_health` (latest PEN-51 check, `warn` when drift), `pack_content_signature` (`not_available`, SAF-50d). Outcome: any `fail` makes `fail`; `warn` and `not_available` do not fail; a thrown error stores `error`.
- Manual run: `POST /api/v1/about/install-check` (`configuration.administer`), rate limited to 1 per minute per organization.
- API: `GET /api/v1/about/releases` (`.SignedIn()`: version, date, change list, migration list, upgrade facts, last check outcome and time); `GET /api/v1/about/install-checks` (`configuration.view`: the stored results with details). No licence key, expiry or activation field is added (PLT-05 AC1 stays true).
- Screen: the existing About page gets a "Release" section (list of releases newest first) and, for `configuration.view`, an "Install checks" section (list/detail pattern); strings in a lazy strings file; no change to the initial bundle (600 kB never raised).
- Audit (same transaction, constants in `PlatformEvents`, rows in the catalog): `platform.release_record.recorded`, `platform.install_check.completed` (carries outcome), `platform.install_check.failed` (the check could not run).
- Retention: record types `release_record` and `install_check_result` (event `created`, `purge: false`) in `system-seed.json`. RS: audit, retention, export (both tables are in the tenant complete export automatically).
- Protected attributes: none; AI has no path to either table (D30).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair (AI lens) [SME]: an upgrade is evidence only if the result is stored where the licensee can see it; a console line that scrolls away is not evidence [V grounding K6].
- Walter Fontaine (AI lens) [SME]: the page may say "check passed" for the listed checks and must not say the system is validated; the checks listed are the only claim [INF].

## Acceptance

### PEN-50-AC1: Release record appears after an upgrade

- **Given** an organization on version 1.0.0 and an upgrade to 1.1.0 recorded by ops on 2027-01-18 (outcome succeeded, from 1.0.0), with a build resource of 3 change items and 5 migration ids
- **When** the Worker cycle runs and a signed-in user opens About
- **Then** `GET /about/releases` lists 1.1.0 released 2027-01-18 with the 3 change items, the 5 migration ids, previous version 1.0.0 and upgrade outcome succeeded, plus the last check outcome and time; the older 1.0.0 record is still listed

### PEN-50-AC2: Self-check result is stored and shows details to administrators

- **Given** the upgrade in AC1
- **When** the self-check runs
- **Then** an `install_check_result` with `trigger: upgrade`, outcome `pass` and checks `audit_chain`, `migrations_applied`, `rls_forced`, `key_ring_protected`, `clock_health` (all pass) and `pack_content_signature` (`not_available`) exists; an administrator with `configuration.view` sees the details, an ordinary user sees only outcome and time

### PEN-50-AC3: A broken chain gives a fail; a check error is not a pass (negative)

- **Given** a test database where one audit row's hash was altered by the owner role, and a second run where `platform.migration_ids()` is dropped
- **When** the self-check runs for each
- **Then** the first stores outcome `fail` with `audit_chain` detail naming the first broken sequence and writes `platform.install_check.completed` with outcome fail; the second stores outcome `error`, writes `platform.install_check.failed`, and About shows "check could not run", never "pass"

### PEN-50-AC4: Tenant isolation

- **Given** organization A with release record 1.1.0 and a check, and organization B with its own records
- **When** a B administrator opens About and requests A's install check id
- **Then** B sees only B's rows, A's id answers 404 `not_found`; a B user without `configuration.view` requesting `/about/install-checks` gets 403; negative control: the A administrator gets 200 for the same id

### PEN-50-AC5: Idempotent and concurrent

- **Given** two Worker processes and the same version change at 2027-01-18T06:00:00Z
- **When** both run the cycle at once and then again
- **Then** exactly one `release_record` for (org, 1.1.0) and one install check with trigger `upgrade` exist, the loser of the unique key is a no-op, and `platform.release_record.recorded` was written once, in the same transaction as the row

### PEN-50-AC6: No licence fields and no build drift

- **Given** the About response and the built assembly
- **When** the PLT-05 AC1 test and the structural migration-list test run
- **Then** the response has no licence key, expiry or activation field, and the embedded `migration_list` equals the `[Migration]` ids (a test that removes one id fails, as the negative control)

## Deferred

The pack content signature check (REC-44 via PLT-37) and permission smoke tests are reported `not_available` because the underlying features do not exist (SAF-50d). They are not built in this run.

## Resolution (Run 9 R7)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aadc4fa (QA, before the code; WIP dc7ccad2); code d9474f6a, 8905482b (M110 and the R7 backend, R6 create routes require an operation id), aef55744 and 09370625 (screens), c783caa8 (D1 signing time, D2 retained records stay readable), 647ef36a and 66e1c9cb (K740: the database clock on every signing path), 56ddef49, 6915e549, 5af52d5b (QA test fixes and the K741 amendments authorized by the Orchestrator), b83fe43e (release notes Module K section), 0d02d59b and ba750b17 (QA E2E spec fixes).
- Suites: unit R7 9 red -> 9/9, full unit 2220/2220; structural Run9RoundR7 59/73 red -> 73/73 (+ slices 143, 76, 153; release notes 6/6); integration R7 91/93 red -> every R7 class green (Run9.R7 93/93 with isolation); regression Export 263/263, Pack|Run9.R2 183/183, Permit|Hold|Run9.R5 330/330, Run9.R6 59/59, Visibility|Run9.R4 146/146, Audit 442/442, Isolation 1568/1568; signing classes after K740/K741: R2RetentionAnchor 13/13, R3SignatureContent 16/16, R3StepUp 14/14, R3GroupAck 7/7, R3SlotView 4/4, R3Amendment 5/5, R3Certification 7/7, Run3 Signature|Closeout|Seal 115/115; frontend R7 7 red -> 7/7, full 2028/2028; ng build initial 599.00 kB of 600 kB; E2E run9-r7 first pass 1/3 (spec route and selector defects, one screen fix), then 3/3 three times; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r6 + assets-r4 + locations-r4 23/24 then the run9-r6 timing race fixed in the spec (a0379d59) and run9-r6 3/3 three times; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Platform, export protection, release evidence, clock health and pack switch-off are RS for Owner (Gate 5: K717-K742). Deferred UI recorded in finding R9-F22. The orchestrator closes after merge.
