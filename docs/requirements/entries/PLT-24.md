---
id: PLT-24
title: "Export with audit trail"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["A7"]
owner-overlap: "Owner (record export); PLT-41 owns the complete export."
screens: ["scr-aud-event-list", "scr-aud-event-detail", "scr-aud-seal-list", "scr-aud-export-list", "scr-aud-export-add"]
components: []
---

# PLT-24 - Export with audit trail

## Requirement

Verbatim from the Module H table (priority column: Must (1a); source: REG 21 CFR 11.10(b); SME:WF; open question: none):

> **Export with audit data**: any record can be exported in readable and electronic form with its audit trail

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine: export holds fields, full audit trail, signatures (name, time, meaning, version signed), file hashes, retention status and holds, a manifest, and the chain verification result [V Consult_Walter_Fontaine s3].
- 21 CFR 11.10(b): accurate, complete copies in human-readable and electronic form [V 21cfr11 mapping s1]. Lens only; no compliance claim.

## Acceptance

### PLT-24-AC1: Single record export

- **Given** an authorized user and a record with edits and an attached file
- **When** they export it with audit trail
- **Then** the output (readable and electronic) contains fields, the full audit trail, attached files with hashes and revision history, retention status and holds, and a manifest with who, when, scope and schema version; the export is itself an audit event

### PLT-24-AC2: No permission (negative)

- **Given** a user without the export permission
- **When** they request an export
- **Then** refused and the attempt is logged

### PLT-24-AC3: Other organization (negative)

- **Given** a record id of organization B
- **When** A's user exports it
- **Then** 404 and the attempt is logged

### PLT-24-AC4: Chain result is quoted

- **Given** an export requested
- **When** it is produced
- **Then** the manifest quotes the audit chain verification result at export time

### PLT-24-AC5: Verify hashes

- **Given** an export on the exports screen
- **When** Verify hashes is run after one file was altered
- **Then** the mismatch is reported

### PLT-24-AC6: Record with no edits (edge)

- **Given** a record that was only created
- **When** it is exported
- **Then** the audit trail section shows the create event, not an empty section

## Out of scope here

Signature rendering (WOM-51, S2); PDF output beyond print-ready HTML (A16).

## Open questions

- Is a PDF required in S1 or is print-ready HTML acceptable for the 'readable' form? A16 defers PDF.

## Test notes

api: export content and permission. backend: manifest and hash tests. e2e: export request screen.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence ExportTests.PLT24_AC1_AC4_GivenUserRecord_WhenExported_ThenZipHasRecordTrailRetentionReadableAndHashedManifest
- AC2: evidence ExportTests.PLT24_AC2_GivenTechnician_WhenExporting_Then403AndAccessDeniedAudited
- AC3: evidence ExportTests.PLT24_AC3_GivenOrgBRecordId_WhenOrgAExports_Then404AndNoManifest
- AC4: evidence ExportTests.PLT24_AC1_AC4_GivenUserRecord_WhenExported_ThenZipHasRecordTrailRetentionReadableAndHashedManifest
- AC5: evidence ExportTests.PLT24_AC5_GivenStoredExport_WhenAnEntryIsAlteredOnDisk_ThenVerifyReportsMismatch
- AC6: evidence ExportTests.PLT24_AC6_GivenRecordWithOnlyCreateEvent_WhenExported_ThenAuditTrailNotEmpty
- Review fix round 1 (D88, SR1): site-limited records.export cannot run organization-wide exports or see other people's exports - ExportSiteScopeTests.R6h_SR1_GivenExportLimitedToOneSite_WhenRequestingCompleteExportOrAuditPacket_ThenForbiddenAndNothingCreated, ..._WhenListingOrOpeningOthersExports_ThenOnlyOwnAndOwnSitesVisible, ..._WhenExportingUserOrRole_ThenForbiddenAndNothingProduced
