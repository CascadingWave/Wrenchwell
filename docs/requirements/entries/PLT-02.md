---
id: PLT-02
title: "Upgrade path with rollback"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A18", "DH1"]
owner-overlap: "Owner. PLT-03 backup is the rollback mechanism; PLT-46 for per-tenant scope."
screens: ["scr-plt-opsregister-list"]
components: []
---

# PLT-02 - Upgrade path with rollback

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: STK (migrations additive, never rewrite earlier); SME:PN; open question: none):

> **Upgrade path with rollback** between versions: additive database migrations that never rewrite earlier ones, a pre-upgrade backup step, a tested downgrade or restore

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: rollback means restore the pre-upgrade backup plus the previous image tag, because additive migrations alone give no data downgrade [V Consult_Priya_Nair s3; arch_decisions_brief A18/amendments].
- Priya: expand/contract rule, no destructive change within one release; kill the upgrade at each step and prove restore returns to the prior version [V Consult_Priya_Nair s3].
- Walter Fontaine: an upgrade must not alter or reorder audit rows; the audit chain must still verify after upgrade and after rollback [SME].

## Acceptance

### PLT-02-AC1: Pre-upgrade backup is mandatory

- **Given** an installation at version N and an upgrade package for N+1
- **When** the upgrade command runs and the automatic pre-upgrade backup fails (for example disk full)
- **Then** the upgrade does not start, the operations register shows the upgrade as refused, and the database is unchanged

### PLT-02-AC2: Successful upgrade

- **Given** version N with data in several tables and a successful pre-upgrade backup
- **When** the upgrade runs additive migrations and the health check passes
- **Then** data is intact, the schema version is N+1, the register records kind, scope, times, outcome, performer and checksum, and the audit chain verifies

### PLT-02-AC3: Interrupted upgrade restores to prior version

- **Given** an upgrade killed at each defined step (after backup, mid-migration, before health check)
- **When** the documented rollback is run (restore backup plus previous image tag)
- **Then** for every kill point the installation returns to version N, signs in, row counts and audit chain match the pre-upgrade values, and the attempt is recorded

### PLT-02-AC4: Migrations never rewrite earlier ones (edge)

- **Given** the migration set of N+1
- **When** a structural test compares checksums of all migrations shipped in N
- **Then** no earlier migration file has changed and the build fails if one has

### PLT-02-AC5: Restore target version mismatch

- **Given** a backup taken at N+1
- **When** it is restored onto an installation running image N
- **Then** the restore refuses with a version message and applies nothing

## Out of scope here

Zero-downtime upgrades; automatic data downgrade scripts; point-in-time recovery (documented as a whole-instance option only).

## Open questions

- Maintenance-mode behaviour during upgrade for hosted mode is not specified beyond the runbook (PLT-51).

## Test notes

ops-script: scripted kill-at-each-step harness against the run-scoped database. backend: migration immutability structural test. api: register entries.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence walk record E3 run A (scripts/ops/upgrade.sh --simulate-failure backup: "the upgrade is REFUSED and nothing was changed", register backup failed and upgrade failed "Refused", WW_VERSION unchanged)
- AC2: deviation (D77) - no second release exists, so a successful upgrade from N to N+1 (data intact, schema N+1, register row, chain verify) was not exercised; E3 used the same binaries as "previous" and "new" and logged the container steps as skipped; follow-on: walk docs/runbooks/upgrade.md with the first real N+1 release and the built images; decision D77
- AC3: evidence walk record E3 runs B (mid-migration) and C (before health): automatic rollback to 121 tables / 2,344 and 2,350 rows equal to the pre-upgrade backup, files 38/38, keys 1/1, audit chains intact, register rolled_back. Not walked: the image-tag switch and sign-in after rollback (container steps, --no-containers, D74)
- AC4: evidence MigrationLockTests.O10_GivenCommittedLock_WhenHashingEmbeddedMigrations_ThenAllMatch; MigrationLockTests.O10_GivenTamperedSet_WhenChecking_ThenEveryKindOfDriftIsReported (migrations.lock.json)
- AC5: deviation (D77) - the newer-release refusal is implemented (scripts/ops/restore.sh step 2 refuses a backup with migrations unknown to the release, nothing applied) but untested: no second release exists; follow-on: exercise with the first N+1 backup; decision D77
