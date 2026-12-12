---
id: PLT-46
title: "Per-tenant backup, restore and export"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A2", "A18", "DH2"]
owner-overlap: "Owner. PLT-03 whole-installation; PLT-41 export."
screens: ["scr-plt-tenant-detail", "scr-plt-opsregister-list", "scr-aud-export-list"]
components: []
---

# PLT-46 - Per-tenant backup, restore and export

## Requirement

Verbatim from the Module H table (priority column: Must; source: SME:PN; PLT-03, PLT-41; open question: none):

> **Per-tenant backup, restore and export** (including files and audit data); restoring one tenant does not touch the others

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: shared schema makes per-tenant restore harder; a tenant-scoped dump (COPY with org filter, files, audit chain); a replace-style restore discards later records and must be recorded, not hidden; not a point-in-time rewind of shared tables [V Consult_Priya_Nair s3].
- Walter Fontaine: restores are audited and no history lost silently; purged records persist in old backups [V Consult_Priya_Nair s7].

## Acceptance

### PLT-46-AC1: Restore of A does not touch B

- **Given** organizations A and B active; yesterday's backup of A
- **When** A is restored from it
- **Then** B's records written since the backup are untouched, A's restore is logged and audited and described as a replace of A's data

### PLT-46-AC2: Tamper detection

- **Given** a tenant backup file altered
- **When** restore is attempted
- **Then** the checksum fails and nothing is applied

### PLT-46-AC3: Version mismatch

- **Given** a backup from another version
- **When** restore
- **Then** refused with a message

### PLT-46-AC4: Export completeness

- **Given** A's tenant export
- **When** it is produced
- **Then** it contains files and audit data, row counts and checksums match the source, and no B rows are present

### PLT-46-AC5: Restore into a clean environment

- **Given** A's tenant-scoped dump
- **When** restored into an empty installation
- **Then** A's users can sign in and the audit chain verifies

### PLT-46-AC6: Interrupted restore (edge)

- **Given** the restore is killed midway
- **When** the tenant state is read
- **Then** it is atomically in the prior state or clearly marked 'restoring' with sign-in held; never half applied

### PLT-46-AC7: Maintenance mode

- **Given** a restore of A in progress
- **When** A's users and B's users make requests
- **Then** A is held in maintenance for the restore; B is unaffected

## Out of scope here

Point-in-time per-tenant rewind (documented as not provided); cross-version restore migration.

## Open questions

- Whether operator or tenant administrator triggers a restore in installed mode.

## Test notes

ops-script: tenant dump/restore tests with two tenants. backend: checksum and atomicity. api: register entries.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: deviation (D77) - in-place replacement of one organization in a live installation is not built (import goes into a database without that organization); built part shown in E2 import 2 (acme imported beside northwind: northwind audit chain 20 events before and after, untouched; import audited); follow-on: in-place tenant restore with a maintenance hold; decision D77
- AC2: evidence walk record E2 tampered exports (a changed zip byte refused by checksum; a changed asset tag with recomputed SHA256SUMS refused by the manifest check; nothing applied)
- AC3: deviation (D77) - the version check is implemented (tenant-import.sh and Wrenchwell.Tools TenantImport refuse an export taken at another migration level: "Version mismatch ... Nothing was applied") but not exercised: no second release exists (same reason as PLT-02 AC5); follow-on: exercise with the first N+1 release; decision D77
- AC4: evidence ExportCompletenessTests.PLT41_PLT40_AC3_GivenCompleteExport_WhenRead_ThenEveryOrganizationTableAndItsColumnsAreDescribed (D85); ExportTests.PLT41_AC1_AC3_GivenCompleteExport_WhenJobRuns_ThenCountsAndHashesMatchAndNoOrgBRows; walk record E2 export (manifest, 1,032 rows, SHA-256 per entry, chain intact)
- AC5: evidence walk record E2 import into a clean database (audit chain intact 232) and the D85 round trip (chain intact 281); deviation (D77) - credentials are never exported, so A's users sign in only after a password reset (E2: 5 passwords replaced, must change; one administrator set at import); follow-on: none (by design); decision D77
- AC6: deviation (D77) - the in-place "restoring" state with sign-in held is not built (no in-place replacement); built part: the import is one transaction and E2 import 1, stopped by a database check, rolled back completely (0 organizations, 0 files afterwards); follow-on: with in-place tenant restore; decision D77
- AC7: deviation (D77) - maintenance mode for an organization being restored is not built (no in-place replacement); follow-on: with in-place tenant restore; decision D77
