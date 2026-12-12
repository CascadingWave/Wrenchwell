---
id: RPT-17
title: "Audit packet (core-record packet: ZIP of HTML view, CSV/JSON and attachments, queued)"
module: "Reporting and KPIs (RPT) - Audit packet"
priority: Must
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-G-reporting-and-kpis.md:37 (RPT-17); Runs/Run6/work/grounding_B.md section 3 RPT-17, section 4, section 6 item 10; grounding_A.md 2.1 (AuditPacketAsync), 2.2; Addendum Run 6 D14, D13, D21, D22, D26"
parent: "RPT-17 (Module G). Round R4. Must for core records (work order, asset, PM schedule); packs follow with the packs (Should). PARTIAL by ruling RS4 for the readable form (HTML, no PDF)."
decisions: ["D14", "D13", "D3", "D21", "D22", "D26", "RS1", "RS4", "RS5", "RS9"]
owner-overlap: "PLT-31 (the one export service; the packet scope), PLT-24 (record export with audit, the single-record scope that is reused), PLT-22 (audit), RPT-15 (compliance reports), REF-66 and the pack packets (later, use this packet), PLT-41 (tenant export, unchanged)"
screens: ["scr-rpt-packet"]
components: ["RecordPacketService", "ExportService (extended, Wrenchwell.Modules.Exports)", "ExportKinds.RecordPacket", "background_job_record kind report_export", "PacketHtmlView", "IFileService", "ReportingEvents"]
---

# RPT-17 - Audit packet

## Requirement

Source text (Module G, controlling): "**Audit packet** (the packet scope of the export service, PLT-31): one action bundles an asset, vehicle, permit or work order with its history, audit trail, certificates and attachments in readable and electronic form. **Core-record packet is a Must (1a) with an acceptance test: a permitted user retrieves the complete packet for one record in under one minute** (the time limit and the test record size to be confirmed with a practitioner); pack records follow with the packs (Should). Producing a packet is audited (PLT-22)."

**PARTIAL by ruling (RS4).** "Readable form" implies PDF; no PDF engine exists (D58). The packet is a ZIP holding a printable HTML view, CSV and JSON, the audit trail and the attachment files. Vehicle and permit packets belong to the Fleet and Safety packs (not built); the packet kinds built now are work order, asset and PM schedule (D14). Pack-record packets are listed as deferred, not as failed.

Screens: scr-rpt-packet (request a packet for a record, see queued, running, ready, failed, download; opened from a work order, asset or PM schedule "Audit packet" action and from the Packets menu entry; route under the one lazy parent `reports`, child path a proposal). Main action top right: "Request packet" (disabled with the reason in text when the role cannot, UI Standard 9.4). Phone layout 320 px for the status list.

**Permission (RS1, RS5, conservative):** `records.export` on ALL sites (as the existing audit packet, `Modules.Exports/ExportService.cs:62-72`, R6h SR1) PLUS `reports.export` PLUS the record's own area `view` at the record's site (404 when out of view). A grant limited to named sites is refused with 403 before anything is read, queued or written. This is stricter than the existing single-record export of an asset (site-bound, `SiteBoundTypes`, `ExportService.cs:60`) on purpose; the existing PLT-24 single-record export is unchanged.

REUSE (confirmed paths): `Modules.Exports/ExportService.cs` (`RequestAsync` :62, `SingleRecordAsync` :89 with the asset attached-documents precedent at :95-99, `AuditPacketAsync` :218 audit trail only, `QueueTenantFullAsync` :232 with `BackgroundJobRecord` and `RunQueuedFairAsync` at `Hosting/OrganizationJobs.cs:73,109-111`); `ExportKinds` (`Exports.Contracts`: single_record, audit_packet, tenant_full); `ExportManifest` and the retention stamp (`stamper.StampAsync`); the returned-only-to-the-requester rule (Run 5 import file precedent); `Modules.Files` for attachments; `CsvText`. NET-NEW: `ExportKinds.RecordPacket`, the packet builder, the packet job kind (D13 `report_export`), the HTML view template, the screen, `reporting.packet.created`. The existing audit packet (date range, audit trail only) stays and is listed as a sibling.

### Packet contents (D14), per record type

Work order: the record and every field; status history (`work_order_status_event`); comments; the attachments list and the attachment FILES; closeout and cost (cost only with `work_orders.view_costs` at the order's site, otherwise absent); part lines; time entries; clocks and extensions; the audit trail of the record. Asset: the record, history, status events, meters and readings summary, attached documents (files), PM schedules, work-order list (ids and status), calibration records, the audit trail. PM schedule: the record, versions (`pm_schedule_version` snapshots), cycles (`pm_cycle`), generated orders, the audit trail. Each part appears as `records/<kind>.csv` and `records/<kind>.json`, the readable view as `index.html` (self-contained, `@media print`, as-of line, manifest with SHA-256 of every file), attachments under `files/` with their revision hashes. The packet never contains secrets (the existing `IsSecretColumn` redaction, `ExportService.cs:56`), never another record's data, and a cost column the requester may not see is ABSENT, not zero.

### State table (packet request)

| From | To | Rule |
|---|---|---|
| (new) | Queued | request accepted; `X-Client-Operation-Id` makes a retry return the first request (D26) |
| Queued | Running | Worker takes it in fair round-robin (`RunQueuedFairAsync`) |
| Running | Ready | file stored with a retention stamp; readable ONLY by the requester |
| Running | Failed | error type logged (no content); requester notified; may be requested again |
| Ready | Expired | after the stored-file retention period (rule data, default 30 days, to confirm); the audit event stays |

Events: `reporting.packet.created` (record type, record id, formats, file count, byte size, the requester; no content) ONE event per packet, written by the job in the requester's tenant scope at completion (Ready or Failed, carrying the outcome); the request itself is recorded in `background_job_record`. Per-tenant limits `FileStorageBytes`, `ConcurrentJobs`, `RequestsPerPeriod` apply (`ExportService.cs:77-79`).

### One-minute target (D14)

The target applies to a core-record packet of typical size: the test record is ONE work order with 20 history events and 5 attachments (attachments of up to 5 MB each, orchestrator default). Measured from request to Ready on the Developer stack with one Worker; the build records the elapsed time and fails the integration test above 60 seconds. A larger packet (a record with 200 history rows, 50 audit rows and 10 attachments of 5 MB, the grounding_B default) is run as a MEASURED, REPORTED case with no pass limit, and its time is entered in the Gate 5 package; the practitioner confirmation of the limit and the size stays open (grounding_B gap 10, [U]).

## SME lens notes

AI persona lenses, not experts; no legal sign-off and no claim of compliance with 21 CFR 11 or 117. Tags: [V] [SME] [INF] [U].

- Walter Fontaine [SME]: an auditor asks for everything on one record at once; a missing attachment or audit row is worse than a slow packet, so the manifest lists every file with its hash and a count check [V Module G RPT-17].
- Terrence Boudreaux [SME]: vehicle and permit packets arrive with their packs; the packet service takes a record type so they plug in later [INF].
- Priya Nair [SME]: a packet is the largest single disclosure; all-sites export permission, delivery to the requester only and one audit event are the controls [INF].
- The ZIP is the "electronic form"; the HTML view is the "readable form" in place of a PDF (PARTIAL by ruling) [V grounding_B section 4].
- Roles, retention, export: RS; stricter option taken (RS1, RS5, RS9).

## Acceptance

### RPT-17-AC1: Work-order packet within one minute

- **Given** one work order with 20 history events and 5 attachments of 1 MB, and a user with records.export on all sites, reports.export and work_orders.view
- **When** the user requests a packet in formats readable and electronic
- **Then** the request is Queued, the Worker moves it to Ready in under 60 seconds, the ZIP holds `index.html`, `records/*.csv`, `records/*.json`, `audit-trail.json`, `files/` with all 5 attachments, and a manifest whose SHA-256 values match the files, and the elapsed time is recorded

### RPT-17-AC2: Packet contents are complete and consistent

- **Given** the work order of AC1
- **When** the ZIP is unpacked
- **Then** the history rows equal the 20 events, the audit rows equal the record's audit trail, the attachment count equals 5, the readable view opens without network access, and a count mismatch between manifest and files fails the build of the packet (status Failed, not a silent partial)

### RPT-17-AC3: Asset and PM schedule packets

- **Given** an asset with two documents and one PM schedule with three cycles
- **When** each packet is requested
- **Then** the asset packet holds the documents' files and the PM schedule, and the PM schedule packet holds its version snapshots and the three `pm_cycle` rows, each with its own audit trail, and no other record's rows

### RPT-17-AC4: Permission, all sites and site scope (negative)

- **Given** user U1 with records.export on Site A only, user U2 with all sites but no reports.export, and user U3 with all sites and both verbs but no view of Site B asset X
- **When** each requests a packet for a Site A work order, and U3 requests one for asset X
- **Then** U1 gets 403 before anything is queued, U2 gets 403, U3 gets 404 for asset X (out of view), nothing is stored and no job record is created

### RPT-17-AC5: Cost columns omitted without view_costs

- **Given** a closed work order with a frozen cost and a requester without work_orders.view_costs
- **When** the packet is produced
- **Then** `records/cost.*` and the cost fields in the HTML and JSON are absent (not zero), the manifest does not list a cost file, and with view_costs the same packet includes them

### RPT-17-AC6: Delivered to the requester only, audited once

- **Given** a Ready packet requested by U4
- **When** U5 (also an administrator) asks for U4's file, and U4 downloads it
- **Then** U5 gets 404, U4 receives the ZIP, exactly one `reporting.packet.created` event exists with the record type, id, file count and size and no content, and the file carries a retention stamp

### RPT-17-AC7: Idempotent retry and failure (negative)

- **Given** a request sent twice with the same X-Client-Operation-Id, and a packet whose attachment file is missing from storage
- **When** the second request arrives and the job runs
- **Then** one job and one packet exist, the second request returns the first, and the missing-file packet is Failed with a stable error code, the requester is notified, no partial ZIP is offered, and the failure log holds the org id and error type only

### RPT-17-AC8: Isolation and the hosted operator

- **Given** a user of organization B, and a hosted platform operator
- **When** each asks for or downloads an organization A packet
- **Then** B gets 404, the operator has no path (OperatorBoundaryTests), and the isolation class covering the packet tables names NC1_ and NC2_ methods

### RPT-17-AC9: Sibling regression, the existing audit packet and single-record export

- **Given** the existing date-range audit packet and the PLT-24 single-record export
- **When** the record packet kind is added
- **Then** both still work as before (all-sites rule for the audit packet, site-bound asset export), and the heavier measured case (200 history rows, 50 audit rows, 10 attachments of 5 MB) completes and its time is recorded without a pass limit

## Out of scope here

PDF output (PARTIAL RS4); vehicle, permit, appliance and other pack packets (with their packs, REF-66); the tenant export (PLT-41); a packet of several records at once; email delivery of a packet.

## Open questions

- The practitioner's time limit and the test record size (grounding_B gap 10): confirm or replace the 20 events and 5 attachments default.
- Whether the readable view should also be offered alone, without the ZIP, for a record under 1 MB (lean: no).

## Test notes

unit: manifest hashing, secret redaction, cost-column omission. structural: event name registered, no PDF package, `ExportKinds.RecordPacket` handled in `RequestAsync`, no DELETE grant on new tables. integration: every AC above, elapsed-time assertion on the one-minute record, missing-attachment failure, cross-org and site negative controls. e2e: request from a work order, watch the status, download, open `index.html` offline.

## Run 9 amendment (AM-23)

Amended 2026-11-15 by AM-23 (Run 9 round R7; D25: additive, the acceptance above is unchanged and this entry stays Closed for the Run 6
build). The packet can start with a cover sheet built from a pack-defined list of required items, showing present, missing and expired items
with dates; the cover is a list of facts and makes no compliance claim. The build is PEN-48 (`CoverSheetBuilder`, `app.packet_required_item`,
`cover.json`, the `cover` key of `manifest.json`, the first section of `index.html`, `reporting.packet.cover_built`). The time limit of the
original acceptance still applies with a cover: a complete packet for one record in under one minute.

- AM-23-AC1 (the packet starts with the cover): evidence R7CoverTests.PEN48_AC1_GivenFleetListAndRecords_WhenPacketRequested_ThenCoverPresentExpiredMissingWithDates
- AM-23-AC2 (the documents say it, the time limit stands): evidence Run9RoundR7Tests.AM23_AC2_GivenDocs_WhenRead_ThenCoverWordingAppliedAndTimeLimitKept and R7CoverTests.PEN48_AC6_GivenWorkOrderAnd12ItemList_WhenPacketRequested_ThenUnderAMinuteAndOnlyCoverJsonAdded
