---
id: PLT-03
title: "Backup and restore with a restore test"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A18"]
owner-overlap: "Owner. PLT-02 depends on it; PLT-46 narrows it to one tenant."
screens: ["scr-plt-opsregister-list"]
components: []
---

# PLT-03 - Backup and restore with a restore test

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: SME:PN; open question: none):

> **Backup and restore** with documented procedures and a restore test

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: 'Show me the restore.' A backup that was never restored is not a backup; restore into a clean environment is a release-checklist test [V Consult_Priya_Nair s3, s6].
- Priya: DB and files must be backed up together; file store and DB can drift after restore [V Consult_Priya_Nair s6 item 5]. The backup includes a configuration inventory, not secrets [V s3].
- Walter Fontaine: purged records persist in older backups; the documentation must say so [V Consult_Walter_Fontaine s8; spec scr-aud-purge-detail].

## Acceptance

### PLT-03-AC1: Backup is complete and checksummed

- **Given** a running installation with data, uploaded files and configuration
- **When** the documented backup is run
- **Then** an artifact set exists containing database dump, file-store snapshot and configuration inventory (no secret values), with a checksum manifest, and the register records it

### PLT-03-AC2: Restore into a clean environment

- **Given** a backup artifact and a clean host with the same version
- **When** the documented restore procedure is followed
- **Then** the product starts, an administrator can sign in, row counts, file hashes and the audit chain verification result equal the source, and the restore test outcome (passed) and date appear on the operations register

### PLT-03-AC3: Tampered backup (negative)

- **Given** a backup whose database dump has one byte changed
- **When** restore is attempted
- **Then** the checksum check fails and nothing is applied

### PLT-03-AC4: Files and DB consistency (edge)

- **Given** a backup taken while an upload is in progress
- **When** the backup completes and is restored
- **Then** no database row references a missing file, or the manifest reports the orphan explicitly

### PLT-03-AC5: Restore test is a release gate

- **Given** a release candidate
- **When** the release checklist runs
- **Then** the release is blocked if no passed restore test exists for that candidate

## Out of scope here

WAL archiving and point-in-time recovery automation (documented only); off-site replication.

## Open questions

- Backup retention period and storage location are the licensee's choice; the default recommendation is not set.

## Test notes

ops-script: backup, restore into clean container, compare counts and hashes. api: register entries. e2e: sign in after restore.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence walk record E1 backup (scripts/ops/backup.sh: database dump, 35 stored files, 1 key file, SHA256SUMS manifest, row counts equal before and after the dump); register rows written by the backup step shown in E3 (E1 ran --no-register to leave the source untouched)
- AC2: evidence walk record E1 restore into clean wrenchwell_20261030_run1_restore (D75): 120 tables / 2,310 rows equal, files 35/35, keys 1/1, audit chains intact (acme 225, birch 21, e2e 28), register "restore_test succeeded"; compare-counts.sh differences all explained; API smoke on the restored copy (integrator, 2026-10-31, build f75d2a3, port 5402): /healthz 200, organization lookup 200, restored password verified (mfa_required), wrong password 401
- AC3: evidence walk record E1 tampered copy (one byte of database.dump changed: "checksum database.dump: FAILED", "Nothing was applied", target database not created)
- AC4: evidence walk record E1 (backup and restore both report 0 file rows without a file; files 35/35 hash-checked). Note: a backup during an in-progress upload was not simulated
- AC5: deviation (D77) - the release gate on a passed restore test is a release checklist step, not an automated block; follow-on: automate the gate in the release pipeline; decision D77
