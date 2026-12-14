---
id: PEN-48
title: "Packet cover sheet"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R7"
status: Resolved
source: "Module K PEN-48 (Should, Run 2); CG-40; F4 FG10, F6 HG7; FLT-50; HCF-40; grounding K6 section PEN-48"
tag: PARTIAL
decisions: ["Addendum D23", "Addendum D1", "Addendum D27", "Addendum D28", "Addendum D30", "PK12"]
owner-overlap: "RPT-17 (owner of the record_packet job), PEN-13 record types, PEN-28 certifications, PEN-35 and 36 document register, PEN-37 holds, PLT-37 pack content as data (AM-12), AM-23"
screens: ["scr-rpt-packet", "ref-plt-pack-content"]
components: []
---

# PEN-48 - Packet cover sheet

## Requirement

Full source text: "**Packet cover sheet.** The audit packet (RPT-17) can start with a cover sheet built from a **pack-defined list of required items**, showing present, missing and expired items with dates. It is a list of facts and makes no compliance claim (HCF-47)". Priority Should (Run 2). Source rows CG-40; F4 FG10, F6 HG7; FLT-50; HCF-40. Decision: none.

## Grounding

Tag: PARTIAL. REUSE: the RPT-17 packet pipeline (`RecordPacketService`, a `record_packet` job row in `app.background_job_record`, ZIP with `index.html` and `manifest.json`, packet retention rule `packet_retention_days`, size ceiling `max_total_mb` 200). NET-NEW: the pack-defined required-items list, the present/missing/expired evaluation, and the cover section in the packet.

- `backend/src/Wrenchwell.Modules.Reporting/RecordPacketService.cs:219` `RunAsync` builds the ZIP (`records/`, `attachments`, `audit_trail`, `files/`, `index.html`, `manifest.json` with `files_withheld`); kinds are work order, asset, PM schedule only (l.318, 353, 383; others 422 `packet_record_unsupported`, l.73).
- A packet is a `background_job_record` row with `JobKind = "record_packet"` (RequestAsync l.82), record type `record_packet` at `system-seed.json:270`, rule set `reporting.packet` at :630.
- Routes `POST /exports {kind:"record_packet"}` at `RecordsEndpoints.cs:109-115`; rights `records.export` on all sites plus `reports.export` (`HoldsPacketRights` l.60); events `reporting.packet.created|downloaded|failed|cancelled` (`ReportingContracts.cs:34-37`).
- No required-items source exists (grep of `cover`, `required_item`, `missing` in Reporting and seed found nothing).
- Pack content tables `platform.pack_content_version`, `app.pack_flag_definition` exist; pack rule sets carry JSON values (`PackSwitchService.ValueText`).

SAF findings for this row:
- SAF-48a: the K text says "the audit packet (RPT-17)" but the code has two things called audit packet: RPT-17 `record_packet` (a background job) and `ExportKinds.AuditPacket = "audit_packet"` (a date-range audit-trail export, `ExportService.AuditPacketAsync` l.218; CHECK at M005). PEN-48 means `record_packet` only; the `audit_packet` export gets no cover.
- SAF-48b: RPT-17 as built supports only work order, asset and PM schedule. Pack records (a vehicle FLT-50, a surveyor packet HCF-40 per site and date range) are not packet kinds. The cover works for the kinds the packet supports; a cover for a pack record kind arrives when the pack adds that kind. This entry does not add packet kinds.
- SAF-48c: the K row cites `CG-40; F4 FG10, F6 HG7`, which matches the core-gaps line 90.

## Design

Data approach (D1, D23): the list of required items is a tenant table filled from a pack's seed content when the pack is switched on; it is not code and not a platform catalog.

- Table `app.packet_required_item` (new migration, number assigned at build): `org_id, id` (composite PK, UUIDv7), `pack_id`, `record_type` (the packet record type the list applies to, for example `asset`, `work_order`), `item_code`, `label` (1..120), `item_kind` (CHECK: `document`, `certification`, `record`, `inspection`, `attachment_category`), `source_ref` (jsonb: which document class, certification type, record type or attachment category satisfies the item), `needs_valid_through` (boolean), `sort_order`, `content_version_id`, `effective_from`, `effective_to`, standard audit columns. FORCE RLS `ww_tenant_isolation`, no DELETE grant, `tg_reject_delete`, `tg_immutable_keys`, unique open row per (org, pack, record_type, item_code). Retention: reference data, exempt in `docs/audit/table-registration.md` (reason class "reference data"); audit coverage by the two events below.
- Evaluation: `CoverSheetBuilder` in `Wrenchwell.Modules.Reporting`, called by `RecordPacketService.RunAsync` after the record parts are built. For each item active at the as-of date it asks an `IPacketItemFinder` (contract in `Wrenchwell.Modules.Reporting.Contracts`, implemented by the module that owns the data: documents (PEN-35), certifications (PEN-28), pack records (PEN-13), inspections, attachments) for the newest matching item and its valid-through date. Status: `present` (found, and valid-through on or after the as-of site-local date or no date needed), `expired` (found, valid-through before the as-of date), `missing` (none found). Held and withheld items: a found item whose file is withheld from the packet (`files_withheld`) is still `present` and is listed as withheld.
- Output: `cover.json` in the ZIP, a first section "Cover sheet" in `index.html`, and a `cover` object in `manifest.json` (`as_of_utc`, `as_of_local_date`, `time_zone`, `pack_codes`, `counts`, `items[]` with `item_code, label, status, found_on, valid_through, source_record_ref`). With no list (or the pack off) the packet is unchanged and `cover` is null.
- Wording (facts only, HCF-47): fixed footer text, not configurable: "This cover lists items found, not found and past their date in the records at the time shown. It is a list of facts. It is not a statement that any requirement is met." Statuses are the words present, missing, expired. A structural test scans the cover templates and strings for claim words (compliant, passed, approved, certified as meeting).
- Request: existing `POST /api/v1/exports` with `kind: "record_packet"` gains optional `cover` (boolean, default true when a list applies). Read-only list: `GET /api/v1/packet-required-items?record_type=` with `reports.view`, shown on the existing pack content screen `ref-plt-pack-content`. Rights for the packet are unchanged (`records.export` on all sites plus `reports.export`); the cover adds no right and shows no item the requester could not already see in the packet (the item finders run in the requester's tenant context and site grants).
- Worker: the cover is built inside the existing `record_packet` job (`OrganizationJobs.RunJobAsync`); no new job.
- Audit (three segments, written in the same transaction as the job completion, constants in `ReportingEvents`, rows in `docs/audit/event-catalog.md`): `reporting.packet.cover_built` (packet id, record type, record id, counts of present, missing, expired, list version), `reporting.packet_item.registered` and `reporting.packet_item.retired` (when seed content adds or retires a list row).
- Retention: the packet keeps the existing `record_packet` record type and `packet_retention_days` (30); no new record type. RS: export (a cover must not widen what a packet shows).
- Protected attributes: none; AI has no path to edit a list row (D30).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Terrence Boudreaux (AI lens) [SME]: a roadside or shop audit wants one page that says which papers are in the file and which are not; the page must say "not found", never "failed" or "compliant".
- Walter Fontaine (AI lens) [SME]: a cover that implies compliance is worse than no cover; the fixed footer wording and a test over the strings are the control [INF].

## Acceptance

### PEN-48-AC1: Cover shows present, missing and expired with dates

- **Given** the Fleet fixture pack (`test_pack`) is on at site "Depot North" (time zone America/Chicago), asset "Truck 12" has an annual inspection certificate dated 2026-09-10 valid through 2027-09-10, a registration document valid through 2027-02-28, and no brake inspection record, and the pack list names those three items
- **When** a user with `records.export` on all sites and `reports.export` requests a `record_packet` for "Truck 12" on 2027-03-15 at 09:00 local
- **Then** the ZIP's `cover.json` and the first section of `index.html` list the certificate as present (found 2026-09-10, valid through 2027-09-10), the registration as expired (valid through 2027-02-28), the brake inspection as missing, with counts 1, 1, 1, the as-of time and the fixed footer text, and `manifest.json` carries the same `cover` object

### PEN-48-AC2: No list, or pack off, means no cover; unknown item kind refused (negative)

- **Given** the Fleet pack is switched off at "Depot North" (or no list exists for record type `asset`)
- **When** the same packet is requested
- **Then** the packet is built as before with `cover: null` and no cover section; and when seed content names `item_kind: "photo_roll"`, the seed is refused with `422 packet_item_kind_unknown` and no list row is written

### PEN-48-AC3: Facts only, no compliance claim

- **Given** a packet whose cover has 3 present items and 0 missing or expired
- **When** the cover is rendered
- **Then** the page still carries the fixed footer ("... It is not a statement that any requirement is met.") and none of the claim words; the structural scan of cover strings passes and fails when a test string "Compliant" is injected (negative control)

### PEN-48-AC4: Tenant isolation

- **Given** organization A has a Fleet list and the asset "Truck 12"; organization B has no list
- **When** a B administrator requests a packet for A's asset id, and separately requests a packet for B's own asset
- **Then** the first answers 404 `not_found` and creates no job row; the second has `cover: null`; B never sees A's list rows through `GET /packet-required-items`; an out-of-site user (no grant on "Depot North") gets the same 404 for the asset (negative control: the A administrator gets the packet)

### PEN-48-AC5: Audit row in the same transaction

- **Given** a packet job with a cover
- **When** the job completes
- **Then** `reporting.packet.cover_built` is written with the counts in the same transaction as the job's completed state; when the audit write fails the job is `failed` and no file is stored; registering a list row at pack switch-on writes `reporting.packet_item.registered`

### PEN-48-AC6: Core packet time and size limits unchanged

- **Given** a core-size work order record and a cover list of 12 items
- **When** the packet is requested
- **Then** it completes in under one minute (the RPT-17 acceptance) and the ZIP stays under the `max_total_mb` 200 ceiling; a cover never adds files to the packet beyond `cover.json`

## Deferred

Packet kinds for pack records (vehicle, site and date range, surveyor packet) are not part of this row (SAF-48b); each pack that needs one adds the kind and its finder. The cover on the `audit_packet` export is out of scope (SAF-48a).

## Resolution (Run 9 R7)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aadc4fa (QA, before the code; WIP dc7ccad2); code d9474f6a, 8905482b (M110 and the R7 backend, R6 create routes require an operation id), aef55744 and 09370625 (screens), c783caa8 (D1 signing time, D2 retained records stay readable), 647ef36a and 66e1c9cb (K740: the database clock on every signing path), 56ddef49, 6915e549, 5af52d5b (QA test fixes and the K741 amendments authorized by the Orchestrator), b83fe43e (release notes Module K section), 0d02d59b and ba750b17 (QA E2E spec fixes).
- Suites: unit R7 9 red -> 9/9, full unit 2220/2220; structural Run9RoundR7 59/73 red -> 73/73 (+ slices 143, 76, 153; release notes 6/6); integration R7 91/93 red -> every R7 class green (Run9.R7 93/93 with isolation); regression Export 263/263, Pack|Run9.R2 183/183, Permit|Hold|Run9.R5 330/330, Run9.R6 59/59, Visibility|Run9.R4 146/146, Audit 442/442, Isolation 1568/1568; signing classes after K740/K741: R2RetentionAnchor 13/13, R3SignatureContent 16/16, R3StepUp 14/14, R3GroupAck 7/7, R3SlotView 4/4, R3Amendment 5/5, R3Certification 7/7, Run3 Signature|Closeout|Seal 115/115; frontend R7 7 red -> 7/7, full 2028/2028; ng build initial 599.00 kB of 600 kB; E2E run9-r7 first pass 1/3 (spec route and selector defects, one screen fix), then 3/3 three times; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r6 + assets-r4 + locations-r4 23/24 then the run9-r6 timing race fixed in the spec (a0379d59) and run9-r6 3/3 three times; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Platform, export protection, release evidence, clock health and pack switch-off are RS for Owner (Gate 5: K717-K742). Deferred UI recorded in finding R9-F22. The orchestrator closes after merge.
- This entry: the cover toggle and required-items view are deferred UI (R9-F22); the server adds a cover by default.
