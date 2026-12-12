---
id: REF-56
title: "Data packages for EPA notices; the customer files them and the pack records the submission"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-56 (S84 84.106(f)(4), (h)(5)(ii), (i), (m), (l)(13); S82 82.157(f), (m), (l)(11); PLT-31; PLT-04); grounding G4 (REF-56)"
tag: PARTIAL
decisions: ["RR21", "RR16", "RR20", "RR4", "RF8", "PLT-04"]
owner-overlap: "REF-46 extension request (R4, a notice type), REF-53/54 requests, REF-55 chronic statement, REF-57 official, REF-65 addenda only (R6), REF-66 appliance packet (R6, reuses the formats)"
screens: ["EPA packages and submissions (refrigerant/epa)", "Submission record form"]
components: ["packet kind data_package", "layout key epa_package (by rule set)", "RecordPacketService extension", "epa_submission record type", "entry kind epa_response (post_lock)", "POST /exports (kind record_packet, packetKind data_package)"]
---

# REF-56 - Data packages for EPA notices; the customer files them and the pack records the submission

## Requirement

**Data packages for EPA notices; the customer files them.** For each notice type the source describes - extension request, plan relief request, schedule extension request, chronic leaker report, first use of the purge exclusion - the pack assembles the listed fields into a readable package and a CSV through the export service (the F5 text says PDF; see Grounding). The customer submits outside the product. The pack records the date submitted, who, where (platform or email), the EPA reference, and a copy of the submission and any EPA response. The product makes no outbound call to EPA (PLT-04).

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.106(f)(4), (h)(5)(ii), (i), (m), (l)(13); S82 82.157(f), (m), (l)(11); PLT-31; PLT-04 [V]

Open question (F5 file): EPA platform and formats were not collected (Q17)

## Grounding

Tag: PARTIAL. RR21: a `data_package` packet kind with the EPA field order from content; formats are readable HTML in a ZIP plus JSON and CSV (no PDF engine exists; WOM-38, D27 and D58 forbid a PDF library; the F5 "PDF and CSV" wording is a DEVIATION); submission records are addendum-only; no outbound call.

- Packet service: `RecordPacketService` (`Reporting/RecordPacketService.cs:48-130`); kinds in `PacketSectionRules.Kinds` include `pack_record` (`PackR6Rules.cs:193,203`); request `POST /exports` kind `record_packet` (`RecordsEndpoints.cs:120-129`); needs `records.export` at the record's site and `reports.export` (`:39-45`); audited `reporting.packet.created`; hidden-field masking (`PacketSafetyKinds.cs:196-230`); the vehicle kind is the model for a class-data-driven kind (`:82-92,408-419`).
- Formats: only "readable" (HTML in a ZIP, `index.html`, `RecordPacketService.cs:106-111,409`) and "electronic" (JSON and CSV); no PDF. CSV exports neutralize formulas (`CsvStreamWriter`).
- Submission record: customer-entered facts, `document_ref` fields; locked after saving by `lock_on_signing` with a one-slot recorder signature; corrections by addendum (`PackRecordService.cs:908-972`, `NoAddendumFields`); post_lock entries append after lock.
- Document register M099 and field kind `document_ref` (`PackRecordSupport.cs:332`).

F5- findings (G4):
- F5-REF-56-1 (stale premise, high): no PDF engine; resolved by RR21 as HTML in ZIP plus JSON and CSV. The in-house `ProcedurePdf` (`Procedures.cs:483`) is NOT reused.
- F5-REF-56-2: the data package is not the signed record's own packet; it lists the EPA-required fields in the order of the source, a field map: layout key `epa_package`, packet kind `data_package` (additive in `PacketSectionRules.Kinds`), no fork of `RecordPacketService`.
- F5-REF-56-3: "the submission cannot be edited after save": no status-closing at create exists; use `lock_on_signing` and a one-click recorder slot; must not weaken S5f.
- F5-REF-56-4: nothing is sent; the PLT-04 no-egress structural test holds. The two content sets (82.157 email address, 84.106 platform) are two `epa_package` entries per rule set.

## Design

- Content: layout key `epa_package` on the record types of REF-53, 54, 55 and on R4's `refrigerant_extension_request` (additive layout version in R5 for that type only), shape `{by_rule_set {84_106 {fields[{order, label, source_field, citation}], channel_default}, 82_157 {...}}}`; the content author loads the field lists from the source files at authoring time (the spec fixes the mechanism); a field with no data is shown "not recorded", never dropped. `purge_exclusion` has no record type (REF-28 deferred).
- Packet: `POST /exports` with `kind record_packet`, `packetKind data_package`, `packRecordId`: the ZIP holds `index.html` (readable, fields in the content order, banner "not signed" when the source record is not final, "uploaded copy" where the signature mode is attached copy), `package.json`, `package.csv` (formula neutralization); no `.pdf`; the cover footer reads "a list of facts from your records, not a filing, not certified"; hidden fields masked; hash and size in `reporting.packet.created` (payload `kind data_package`, record id, rule set); retention stamped.
- Submission record `epa_submission` (regulated, `lock_on_signing`, slot `recorded_by`, `requires_verb refrigerant.edit` as R4 maps the recording of a submission): `notice_kind`, linked source record (must be final), `submitted_on` (not future), `submitted_by`, `channel` and `where_text` (from the rule-set content list), `epa_reference`, `submission_copy` (document, required at certify), `within_request_clock` (system: true, false or unknown from the request's clock due; informational, never blocks, RR16 wording "no EPA notice recorded"); after lock only addenda (reason, dated) correct a field and `epa_response` entries (post_lock, append-only, reason, document) add the answer later.
- Boundaries: the package is a file the person downloads; the pack never submits, never says filed or approved; no outbound call (structural test).
- Audit: `reporting.packet.created`; new `records.epasubmission.recorded` (payload notice kind, submitted_on, channel, within_request_clock); existing record, entry and addendum events.
- Permissions: package `records.export` at site plus `reports.export`; submission `refrigerant.edit`; the source records keep their own rights.
- Retention: packets follow `record_packet`; the submission follows R6 defaults (three years minimum). Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the coordinator pastes the package into whatever the EPA site asks for; what matters is the fields in the order the form wants them and no blanks hidden [INF].
- Walter Fontaine [SME]: the submission record is evidence of what the customer did; once saved it must not change, and the EPA's reply is added next to it, not over it [INF].
- Priya Nair [SME]: no PDF means no new parser on the server; the ZIP and CSV are plain text; keep the no-egress test pinned [INF].

## Acceptance

### REF-56-AC1: the package lists every content field in order (source acceptance)
- **Given** Alpha, a signed `refrigerant_extension_request` for RC-204 on the 84.106 set whose content `epa_package` lists 9 fields, one of which has no value
- **When** Marcus Bell (`records.export` at Cold Store 2, `reports.export`) requests a `data_package`
- **Then** `index.html` lists the 9 fields in the content order with the empty one shown as "not recorded", `package.json` and `package.csv` carry the same rows, and `reporting.packet.created` records kind `data_package`, the record id and the file hash

### REF-56-AC2: formats are HTML in ZIP plus JSON and CSV, no PDF (RR21)
- **Given** the package of AC1
- **When** the ZIP is opened, and a structural test lists the export writers
- **Then** the ZIP holds exactly `index.html`, `package.json`, `package.csv`; no PDF writer is called; a cell beginning with `=` in the CSV is neutralized; the footer reads "a list of facts, not a filing, not certified"

### REF-56-AC3: submission record cannot be edited after save
- **Given** Marcus (`refrigerant.edit`) drafting an `epa_submission` for the signed request with `submitted_on` 2027-06-14, channel "platform", EPA reference "R-4471" and the submission copy attached
- **When** Marcus signs as recorder, then edits `epa_reference`, then adds an addendum "reference mistyped" with the corrected value, then adds an `epa_response` entry dated 2027-07-01 with the reply document
- **Then** the record locks, the edit is 409 `record_locked`, the addendum is dated and the original stays visible, the response entry appends, and `records.epasubmission.recorded` was written once

### REF-56-AC4: required facts and the clock note
- **Given** a draft without the submission copy, a draft with `submitted_on` in the future, and a request whose clock was due 2027-06-10 with `submitted_on` 2027-06-14
- **When** Marcus signs each
- **Then** the first is 422 `required_field` (`submission_copy`), the second is 422 `occurrence_in_future`, the third is accepted with `within_request_clock` false shown as information ("recorded after the request clock due") and no date moves

### REF-56-AC5: draft package is marked and rule-set content selects the channel
- **Given** an unsigned plan relief request, and two appliances, one on the 84.106 set and one on the 82.157 set
- **When** a package is generated for each source record
- **Then** the unsigned one carries the banner "not signed by the authorized official", each package uses its own rule set's field list and default channel (platform versus email), and a record without an `epa_package` layout is 422 `no_epa_package_layout`

### REF-56-AC6: permissions, masking and cross-organization isolation (negative)
- **Given** a user without `records.export`, Bravo's administrator, and a record whose link field is hidden for the viewer
- **When** each requests a package for Alpha's request
- **Then** the first is 403, Bravo gets 404 with the same body as a missing id, and the hidden field is masked in all three files; NC1 (Marcus requests, 200), NC2 (Marcus records a submission, 201)

### REF-56-AC7: no egress and replay
- **Given** the structural no-egress test and a package request sent five times with one client operation key
- **When** the tests run and the requests are made
- **Then** no HTTP client is referenced in the new files, nothing contacts EPA, and the five requests return one packet row (replays return the first)

## Deferred

PDF output (RR21: not built; a later ruling could adopt a renderer); first use of the purge exclusion (REF-28); EPA's platform or email formats (Q17; the content field order is the only contract); an outbound submission (never, PLT-04).
