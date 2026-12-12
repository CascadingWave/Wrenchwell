---
id: SAF-69
title: "Audit packet for pack records"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-69; core RPT-17, PLT-24, PLT-41 (F1 cites PLT-31), DG4; PEN-48, AM-23, PEN-49"
tag: PARTIAL
decisions: ["Run 12 Addendum S24", "Run 12 Addendum S21", "Run 12 Addendum S23", "Run 12 Addendum S30"]
owner-overlap: "RPT-17 record packet, PEN-48 packet cover, PEN-49 export protection, SAF-65 visibility, SAF-16 to 22 procedures, SAF-32 certification, SAF-37 lockout records, SAF-11 incidents"
screens: ["Packet request dialog (new packet kinds)"]
components: []
---

# SAF-69 - Audit packet for pack records

## Requirement

Full source row text (verbatim):

| SAF-69 | **Audit packet for pack records.** One action bundles for a procedure: every revision with approver and date, all periodic inspections and certificates, the training records of linked employees, the work orders and lockout records that pinned it, related incidents, and the audit trail. Also for an asset (its procedure, exception, inspections), a permit, and a crane or truck (inspections and certifications). Producing a packet is audited. Extension point: RPT-17, PLT-31. **Acceptance:** a permitted user retrieves the packet for one procedure in under one minute (time to confirm with a practitioner, as RPT-17). | Should (Pack-1) | CORE RPT-17, PLT-31, DG4; SME:WF | none |

## Grounding

Tag: PARTIAL (G5). REUSE: the packet job, ZIP, manifest, cover sheet and item finders, single-record export, packet rights and audit. NET-NEW: packet kinds `procedure`, `pack_record`, `permit`, `certification`, `asset_safety` (Addendum S24) and the section assembly.

Evidence (G5; paths relative to C:\REPOS\Wrenchwell_run12):
- Packet kinds as built: `EntityWorkOrder`, `EntityAsset`, `EntityPmSchedule` (`backend/src/Wrenchwell.Modules.Reporting/RecordPacketService.cs:42-44`); anything else answers 422 `packet_record_unsupported` "Audit packets are built for work orders, assets and PM schedules (pack records follow with the packs)." (`:79`).
- R7 spec lists pack record packet kinds as out of scope (`docs/prebuild/FunctionalSpec_Wrenchwell_PackEnablement_R7_PlatformAndExport_v1.md:21`).
- Rights: `records.export` on all sites plus `reports.export` (`RecordPacketService.cs:60-65,76-77`); the packet is readable by the requester only; retention rule `reporting.packet` (`system-seed.json:699`); audited `reporting.packet.created` and `reporting.packet.cover_built` (`CoverSheet.cs:22-60`).
- Cover items: `app.packet_required_item` (`M110:19`), item kinds `document`, `certification`, `record`, `inspection`, `attachment_category` (`Run9R7.cs:184`); finders implement `IPacketItemFinder` (`ReportingR7Contracts.cs:37`; `PackRecordItemFinder` at `R7PackRecordHooks.cs:54`).
- Single-record export covers `pack_record` with followers, retention, holds, audit trail and respects hidden types and fields (`ExportService.cs:37,94-120,152-157`); procedures, permits, certifications, holds are not in `RecordTables`.
- Rows to bundle exist: document revisions with approver and freeze (M099, PEN-35), `document_link`, `document_pin` (`M099:304`), `procedure_authorization` (`M095:420`), certification (`M095:286`), qualifications with scope, `derived_validity` (`M100:80`), `permit_link` (`M099:145`), `hold` (`M099:406`).

SAF findings (G5 SAF-69 section 4):
- SAF-69a: "Extension point: RPT-17, PLT-31": PLT-31 is CSV import and export; the audit export is PLT-24 and the full export PLT-41 (Addendum premise 9). This entry cites PLT-24 and PLT-41.
- SAF-69b: "also for an asset, a permit, a crane or truck": permit, crane and truck are not packet kinds today; RPT-17 core text lists "asset, vehicle, permit or work order" while the code supports 3 kinds.
- SAF-69c: "under one minute" is an RPT-17 acceptance that the packet's job-queue path (`RunQueuedFairAsync`, 200 MB ceiling `max_total_mb`) must keep.

## Design

- New `entityType` values in `RecordPacketService` (S24): `procedure` (a core `document` of kind energy_control_procedure with its pack header record), `pack_record` (any pack record), `permit` (a `work_order_permit`), `certification` (a `certification` row for a crane or truck asset or a pack record), `asset_safety` (an asset with its procedure links, exception claim, inspections and certifications). The existing three stay. The unsupported message is updated to list all eight.
- Sections: each kind has an ordered list of `IPacketSection` implementations (generic, no pack branch, each reads through `IRecordVisibility`): `procedure` gets revisions with approver and date (document revision, approval signature), periodic inspections and certificates (pack records linked to the procedure, certifications), training of linked employees (qualifications with scope document and revision, SAF-34), pinning work orders (`document_pin`), lockout records (pack records linked to the procedure), related incidents, audit trail; `asset_safety` adds the procedure, the exception claim and inspections; `permit` gets the permit, its fields and post-sign entries, linked permits and work orders, signatures; `certification` gets the certification, the inspection records behind it and the asset. The cover sheet (PEN-48) uses `packet_required_items` rows from the manifest.
- Visibility: incidents appear only when the requester passes the SAF-65 rule; otherwise the section is absent without a count or a placeholder. Hidden types and fields follow the seam everywhere (S21, S24).
- Endpoint: the existing packet request and download routes (RPT-17), same permissions (`records.export` all sites plus `reports.export`), request body `entityType` accepts the new values; no new route.
- Audit: `reporting.packet.created` (existing) now carries the kind and the entity id for every new kind, in the same transaction as the job row; `reporting.packet.cover_built` as built. No new event.
- Retention: the packet follows `reporting.packet` as built.
- Time: the one minute acceptance is measured by an integration test on the Developer stack with the fixture below; the practitioner confirmation stays an owed human check (S29).
- Screens: the Packet request dialog lists the new kinds on the procedure, pack record, permit, certification and asset detail screens.
- RS: export, isolation, audit, privacy (incident section).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the auditor test is one machine's certificate in under a minute with proof it was not altered; the packet must include the signature hash and the addenda.
- Imani Broussard [SME]: a packet must not leak a hidden incident through a count or a title.

## Acceptance

### SAF-69-AC1: One action bundles a procedure under one minute

- **Given** Alpha, procedure "LOTO Press 4" with 3 approved revisions (approved 2026-11-02, 2027-01-12, 2027-05-03 by Dana Ortiz), 2 periodic inspections with certificates, 4 trained employees, 6 work orders that pinned it, 2 lockout records, 1 permitted incident, and user Rae Singh with `records.export` on all sites and `reports.export`
- **When** Rae requests a packet with entityType `procedure` for it on 2027-06-01 at 09:00 America/Chicago
- **Then** the job completes within 60 seconds, the ZIP manifest lists the revisions with approver and date, both inspections and certificates, the four training records, the six pinning work orders, the two lockout records, the incident, and the audit trail, and `reporting.packet.created` has kind `procedure`

### SAF-69-AC2: Incident detail is excluded without view (negative)

- **Given** the same procedure and Auditor Sue Ng, who holds the export rights but not the incident view
- **When** Sue requests the packet
- **Then** the packet has no incident section, no incident row in the audit trail section, and no count or placeholder naming one; the rest is complete

### SAF-69-AC3: Permit, certification and asset-safety kinds, and unsupported kinds

- **Given** confined-space permit CS-0031, the monthly certification of "Bridge Crane 2" and the asset "Forklift 12"
- **When** Rae requests entityType `permit`, `certification`, `asset_safety`, and then `calibration_run`
- **Then** the first three produce packets whose manifests list their parts (permit with fields, post-sign entries and signatures; certification with its inspection records and the asset; asset with procedure, exception claim, inspections and certifications); the fourth answers 422 `packet_record_unsupported` with the updated message listing the eight supported kinds

### SAF-69-AC4: Rights and requester-only read

- **Given** user Joe Cho without `records.export` and Rae's finished packet
- **When** Joe requests a packet and Alex Chen (Administrator, not the requester) downloads Rae's packet
- **Then** the request answers 403; the download answers 404 with the same body as an unknown id

### SAF-69-AC5: Tenant isolation with negative control

- **Given** the procedure of AC1 in Alpha and Administrator of Bravo with export rights
- **When** Bravo requests a packet for the Alpha procedure id
- **Then** 404 with the same body as an unknown id and no job row for Alpha content; NC1 Rae's request in Alpha is accepted (202) and NC2 Rae downloads her finished packet (200)

### SAF-69-AC6: Producing a packet is audited in the same transaction

- **Given** a packet request for the procedure and the audit writer forced to fail
- **When** Rae sends it
- **Then** the response is 500 and no job row exists; with the writer working one `reporting.packet.created` row and one job row commit together

## Out of scope here

Date-range audit export (PLT-24, a different feature, SAF-48a); the practitioner confirmation of the one minute time (owed human check).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- New packet kinds need records.export at the record's site and the record's own view verb (F531, F981); created at request (F916), assembled with file count and hash (F991). Owed: the 60-second timing on real data (recorded 0.1 s on the seeded set, F548).
