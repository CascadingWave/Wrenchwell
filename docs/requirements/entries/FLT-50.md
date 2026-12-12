---
id: FLT-50
title: "Vehicle file packet"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R4"
status: Resolved
source: "F4 file row FLT-50 (F4-H); FG10; grounding G4 (FLT-50)"
tag: PARTIAL
decisions: ["FL1", "FL4", "FL6", "FL22", "FL26"]
owner-overlap: "RPT-17 (record packet), PEN-48 (cover sheet, required items), PLT-22 (audit chain), PLT-24/PLT-41 (export scope, the corrected PLT-31 cite), SAF-69 (packet kinds), FLT-21/22/51 (what is in retention), FLT-16 (snapshot), FLT-52 (board)"
screens: ["Vehicle detail (existing; Vehicle file packet action and cover preview)"]
components: []
---

# FLT-50 - Vehicle file packet

## Requirement

**Vehicle file packet.** One action on a vehicle (the packet scope of the export service, PLT-31; RPT-17; RPT-16 names "the vehicle file") bundles, in readable and electronic form: the identification fields and owner; the maintenance schedule with nature and due dates; the history of inspection, repair and maintenance with date and nature; bus test records; every DVIR in retention with defects, certifications and driver review acknowledgments; periodic inspection reports with documentation output and any outside report copies; roadside inspection reports and out-of-service orders; the qualification evidence of each inspector named on those reports; the audit trail, with an admin-run tamper-evidence check result (PLT-22); and attachments. **A cover sheet lists what is included, the date range of DVIRs held, and what is missing or expired** (no passing inspection in the preceding 12 months; no copy of an outside inspection report; bus test overdue; late entries counted). **Acceptance (RPT-17 pattern):** a permitted user retrieves the complete packet for one vehicle in under one minute (time limit and test vehicle size to be confirmed with a practitioner); producing the packet is audited. Extension point: PLT-31, RPT-17, RPT-16, PLT-22. **CORE GAP FG10** (the packet has no pack-defined completeness cover sheet).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.21(b)(2) (report available on demand of an authorized official); 396.3(c); 396.17(c); CORE RPT-17, RPT-16, PLT-31, DG4; SME:TB, WF

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: the packet job, ZIP with readable and electronic files, audit at request, the cover sheet engine and the required-items source, the site-scoped Safety-kind rights, `IAuditChain`. NET-NEW (additive): the `vehicle` packet kind and its sections, cover item kinds that count and pick the latest passing record, the tamper-check line, disposal fields on the cover.

- Kinds are a code list: Retention.Contracts/PackR6Rules.cs:189 `Kinds` (work_order, asset, pm_schedule, procedure, pack_record, permit, certification, asset_safety); Reporting/RecordPacketService.cs:89 refuses others 422 `PacketRecordUnsupported`; the generic `asset` packet has `Sections` `[]` (PackR6Rules.cs:221) and only record, status history, documents and work orders (RecordPacketService.cs:517-540 `AssetPartsAsync`): no pack records, meters, schedule or tamper check.
- Rights: Safety kinds need `records.export` at the record's site plus `reports.export` (Reporting/PacketSafetyKinds.cs `HoldsRights`; RecordPacketService.cs:120-135); core kinds need `records.export` on all sites (:84-86, 403 `PacketNeedsAllSites`). Audit `reporting.packet.created` at request; `ReportingR7Events.CoverBuilt` (:400).
- Cover sheet: Reporting/CoverSheet.cs:22 `CoverSheetBuilder`, statuses present, missing, expired (:31-37), fixed footer "It is a list of facts. It is not a statement that any requirement is met." (:24), needs a site (:43). Items come from `IRequiredItemSource` (pack `packet_required_items`, Retention/R7PackRecordHooks.cs:100-165); item kinds document, certification, record, inspection, attachment_category (Data/HandWritten/Run9R7.cs:184); only a `record` finder exists and it picks the newest record, not the newest passing one (R7PackRecordHooks.cs:54-91).
- Cover cannot express a count, a date range, "no passing inspection in 12 months" or disposal fields (CoverSheet.cs:57-61).
- `IAuditChain.VerifyAsync` exists (Audit.Contracts/AuditContracts.cs:77-82) and runs org-wide in ExportService.cs:506; RecordPacketService does not call it. The admin route `POST /audit/verify` seals and verifies (RecordsEndpoints.cs:41), and `GET /audit/seals` returns the latest verification.
- The packet request route is `POST /exports` with kind record packet and header `X-Client-Operation-Id` required (RecordsEndpoints.cs:109-116).

Findings:
- F4-FLT-50a: "FG10: the packet has no pack-defined completeness cover sheet" is stale; PEN-48 built it for record-kind items. Missing are counts, ranges and derived statuses.
- F4-FLT-50b: PLT-31 is not the packet scope; the Run 12 addendum corrected the cite to PLT-24 and PLT-41; RPT-17 is the packet row. RPT-16 is the compliance catalog (Reporting/ComplianceReports.cs) and does not name a "vehicle file".
- F4-FLT-50c: "qualification evidence of each inspector named on those reports" needs a read across qualifications and evidence records; the packet service has no qualification section (the procedure kind has a training section that reads scoped qualifications, a precedent).
- F4-FLT-50d: the tamper check is org-wide, not per vehicle. The packet shows the latest admin-run result labelled as organization-wide; it does not claim a per-vehicle proof.
- Name: FL22 calls the kind `vehicle`; G4 proposed `vehicle_file`. The ruling name is used.

## Design

- New kind `vehicle` (code, additive in `PackR6Rules.Kinds`; the request entity is the vehicle asset). Rights as the Safety kinds: `records.export` at the vehicle's site plus `reports.export`; a user without the rights, or of another org, or at another site gets 404 (not 403) on the vehicle id. RS (export).
- Sections (code holds the order and the non-pack sections; the record type for each pack section comes from pack data, the layout key `packet_section`, so the code never names a Fleet record type): 1 identification and owner (the vehicle snapshot values as recorded, FL4, plus current attributes); 2 maintenance schedule with nature and due dates (PM schedules, FL7); 3 history of inspection, repair and maintenance (work orders with nature, inspections); 4 bus test records (`bus_exit_test`); 5 DVIRs in retention with defects, certifications and driver review acknowledgments; 6 periodic inspection reports with printed documentation and outside report copies; 7 roadside inspection reports and out-of-service orders; 8 qualification evidence of each inspector named on sections 6 and 7 (the evidence records of FLT-44/45 reached through the named user or name, plus the qualification rows); 9 meters (odometer and engine hours, readings with flags); 10 audit trail rows of the vehicle and its records; 11 attachments. Pack records are listed with their effective values, addenda beside the original; PEN-32 visibility is honoured (a hidden field is omitted, never blanked).
- Cover sheet (extends `CoverSheetBuilder` additively): lists what is included per section with counts; DVIR date range held (first and last `occurred_at`, site-local); new required-item kinds in `packet_required_items`: `latest_passing` (newest record whose derived result is passing, with a window; reads the derived validity of PEN-42/FL16), `count` (matching records, for the late-entry count), `flag` (a condition such as "outside report with no copy on file"). Statuses present, missing, expired. Items shipped as pack data: "periodic inspection passing within 12 months" (missing or expired when none), "outside inspection report copy" (missing when the last inspection was by another party and `copy_on_file` is false), "bus test" (expired when past its due date; only when the `bus` flag is set), "late entries" (count). The footer line stays; no string says compliant.
- Tamper check: request field `includeTamperCheck` (default true). The packet includes the LATEST ADMIN-RUN verification (`AuditChainService.LatestVerificationAsync`): when run, by whom, result (intact or break at sequence N), labelled "organization-wide check". It never runs the check itself (running seals the chain and is an admin action, `audit.view` all sites). When none exists the cover says "no check on record". Event `reporting.packet.tamper_result_included`. RS (export; privacy of audit data): the audit section lists event, time, actor display name, entity; it carries no sign-in or security events, no values of fields hidden by visibility rules, and no other vehicle's rows.
- Disposal (FLT-51): the cover carries disposal date and reason when the vehicle is disposed.
- Timing: the packet is a queued job as built. The one-minute target is MEASURED on a seeded vehicle (24 months of daily DVIRs, about 730 reports, 12 defects with certifications, 3 periodic reports, 2 outside copies, 1 roadside report, 1 order, 4 inspector evidence records, 18 months of meter readings, 5,000 audit rows, 40 attachments); the measured time is recorded in the test output. The practitioner's threshold and vehicle size stay an owed check.
- Endpoints (existing): `POST /exports` (`records.export` at the site, `X-Client-Operation-Id` required), `GET /exports/{id}`, `GET /exports/{id}/file`, `POST /exports/{id}/cancel`; the vehicle detail response already carries `CanRequestPacket`. No new route.
- Audit: existing `reporting.packet.created` (kind `vehicle`, vehicle id, site, formats, cover choice, tamper option) at request in the same transaction, `ReportingR7Events.CoverBuilt`; the download is audited by the existing export path; new `reporting.packet.tamper_result_included`. Retention: the packet file follows the export retention rule as built. Protected data: no secrets; the packet is delivered to the requester only (404 to others, as built).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: his test is whether a manager can hand the file over in one click; a gap listed on the cover is worth more than a packet that looks full.
- Walter Fontaine [SME]: a packet that hides a gap is worse than none; the cover says what is missing and the check result is an organization fact, not a per-truck promise.

## Acceptance

### FLT-50-AC1: one action builds the complete packet with a cover sheet (source acceptance)
- **Given** vehicle 114 at Depot North with the seeded history above, and fleet manager Gina Broussard holding `records.export` at Depot North and `reports.export`
- **When** on 2027-10-04 Gina requests a `vehicle` packet with readable and electronic formats and operation id d90e-11
- **Then** the job completes, the ZIP holds all eleven sections, the cover sheet lists each section with counts and the DVIR date range 2025-10-05 to 2027-10-03, and `reporting.packet.created` and the cover event are written; the measured build time is under 60 seconds and recorded in the test output

### FLT-50-AC2: the cover lists what is missing or expired
- **Given** vehicle 207 whose last periodic inspection was on 2026-08-20 by Gulf Coast Truck Repair with `copy_on_file` false, a bus flag set with the last bus test on 2027-05-01 and a 90-day interval, and 3 DVIRs with the late flag in 2027-09
- **When** Gina requests the packet on 2027-10-04
- **Then** the cover shows "periodic inspection passing within 12 months": expired; "outside inspection report copy": missing; "bus test": expired (due 2027-07-30); "late entries": 3; and the footer "It is a list of facts. It is not a statement that any requirement is met."

### FLT-50-AC3: the tamper check is the latest admin-run result, never run by the packet
- **Given** an administrator ran the chain check on 2027-10-01 with result intact, and Gina has no `audit.view` on all sites
- **When** Gina requests the packet with `includeTamperCheck` true, and later after an organization with no check on record requests one
- **Then** Gina's packet states "Organization-wide check run 2027-10-01 by the administrator: intact" and `reporting.packet.tamper_result_included` is written; the other packet states "no check on record"; in neither case did the packet job seal or verify the chain

### FLT-50-AC4: rights and isolation with negative controls
- **Given** Alpha's vehicle 114, a user with `records.export` at Depot South only, an administrator of Bravo, and Gina
- **When** the Depot South user and Bravo's administrator request a packet for vehicle 114, and when Bravo's administrator calls `GET /exports/{id}/file` for Gina's packet
- **Then** every one of those calls answers 404 with the unknown-record body and creates no job and no audit row; negative control NC1 (Gina requests, 202) and NC2 (Gina downloads her own file, 200)

### FLT-50-AC5: audit data is private and respects visibility
- **Given** a vehicle whose DVIR layout has a field hidden from Gina by a visibility rule, and sign-in events for drivers
- **When** Gina's packet is built
- **Then** the DVIR section omits the hidden field, the audit section contains no sign-in or security events and no rows of other vehicles, and actor names appear only as display names

### FLT-50-AC6: retry and idempotency
- **Given** the request of FLT-50-AC1
- **When** it is retried with the same operation id, and once without any operation id
- **Then** the retry returns the first job id and builds one packet; the call without the header answers 400 `operation_id_required`

## Deferred

The practitioner threshold for the one-minute target and the test vehicle size are owed checks (FL22); this round measures on seeded data.
