---
id: PLT-41
title: "Complete data export in open formats"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A17", "A18"]
owner-overlap: "Owner. PLT-24 single-record export; PLT-46 per-tenant backup."
screens: ["scr-aud-export-list", "scr-aud-export-add"]
components: []
---

# PLT-41 - Complete data export in open formats

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: SME:PN; HO (exclusive tier); open question: none):

> **Complete data export** in open formats with documented schema, including files and audit data; supports an exclusive-tier handoff

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: includes every record, file, audit event, signature, hold and retention status, with file hashes and a documented schema; restores into an empty environment [V spec fn-aud-full-export].
- Priya Nair: row counts and checksums must match the source and no other tenant's rows may appear [V Consult_Priya_Nair 'Given/When/Then additions' PLT-46].

## Acceptance

### PLT-41-AC1: Complete export content

- **Given** an organization with records, files and audit events
- **When** an authorized administrator requests the complete export
- **Then** open-format files with a documented schema contain every record, file, audit event, hold and retention status; manifest row and file counts match the source; files carry hashes

### PLT-41-AC2: Restores into an empty environment

- **Given** the export
- **When** it is imported into an empty installation
- **Then** records, files and audit chain verify and counts match

### PLT-41-AC3: No other tenant rows (negative)

- **Given** two organizations
- **When** A exports
- **Then** no B rows or files appear anywhere in the output

### PLT-41-AC4: Permission

- **Given** a user without export permission
- **When** they request it
- **Then** refused and logged; a granted export is an audit event

### PLT-41-AC5: Large export (edge)

- **Given** an export exceeding the import-size/job limit
- **When** it runs as a background job
- **Then** it completes via the job monitor, the file is available, and a failed job shows in the monitor

## Out of scope here

Exclusive-tier handoff contract terms; scheduled automatic exports.

## Open questions

- Open format choice (CSV plus JSON assumed) and schema versioning policy.

## Test notes

backend: export builder tests. ops-script: import into empty environment, count/hash comparison. api: permission.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence ExportTests.PLT41_AC1_AC3_GivenCompleteExport_WhenJobRuns_ThenCountsAndHashesMatchAndNoOrgBRows
- AC2: evidence walk record E2 (acme export imported into clean wrenchwell_20261030_run1_tenant: every organization table n of n, 9 files SHA-256 checked, audit chain intact 232) and the D85 round trip (into clean wrenchwell_20261030_run1_tenant2: team_role_assignment 1 of 1, 962 rows, 8 files, chain intact 281); deviation (D77) - credentials are never exported (sessions, MFA factors, recovery codes, password verifiers): users reset passwords and one administrator can be set at import; follow-on: none (by design); decision D77
- AC3: evidence ExportTests.PLT41_AC1_AC3_GivenCompleteExport_WhenJobRuns_ThenCountsAndHashesMatchAndNoOrgBRows
- AC4: evidence ExportTests.PLT41_AC4_GivenTechnician_WhenRequestingCompleteExport_Then403
- AC5: evidence R6dClosureTests.PLT41_AC5_GivenCompleteExport_WhenItRunsAsBackgroundJob_ThenMonitorShowsItAndFileAvailable
- Review fix round 1 (D88, SR1): the complete export needs records.export on all sites - ExportSiteScopeTests.R6h_SR1_GivenExportLimitedToOneSite_WhenRequestingCompleteExportOrAuditPacket_ThenForbiddenAndNothingCreated
