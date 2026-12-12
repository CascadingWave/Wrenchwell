---
id: REF-66
title: "Appliance compliance packet: one action, readable and electronic"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-66 (RPT-17; PLT-31; PLT-24; PD8); grounding G5 (REF-66); Run 14 Addendum RR24, RR21"
tag: PARTIAL
decisions: ["RR24", "RR21", "RR3", "RR7", "FL22", "PEN-48"]
owner-overlap: "REF-56 (data_package kind and EPA submissions, R5; same Kinds list), REF-23/24 (rate results and restatements, R3), REF-29 to REF-39 (clocks), REF-60 (stamps), REF-64 (retention section), REF-67 (reports, R7), Fleet FLT-50 (vehicle packet, the pattern)"
screens: ["Appliance detail: Appliance packet action", "Packet request dialog (existing)", "Packet viewer (existing, readable)"]
components: ["PacketSectionRules (kind appliance, ApplianceSections)", "RecordPacketService (appliance gatherer)", "PacketSafetyKinds (visibility, ApplianceFileAsync)", "class pack_config appliance_file", "CoverSheet (cover facts)", "reporting.packet.created"]
---

# REF-66 - Appliance compliance packet: one action, readable and electronic

## Requirement

**Appliance compliance packet.** One action produces for one appliance, in readable and electronic form: the record and every revision; every transaction; every rate result with inputs and any restatement; every clock with dates and versions; extensions and EPA submissions; leaks and tests; inspections; plans; technicians' certification stamps; ALD records; and the audit trail. It is the appliance scope of the packet in RPT-17 and respects the caller's permissions. A permitted user retrieves the packet for one appliance in under the RPT-17 time limit (to be confirmed with a practitioner); producing it is audited.

Priority (F5 file): Must (Pack-1)

Source (F5 file): RPT-17; PLT-31; PLT-24; PD8; SME:CL, WF

Open question (F5 file): none

## Grounding

Tag: PARTIAL. The packet engine is REUSE; a new `appliance` kind with its sections is additive code, as `vehicle` was (Run 13 FL22).

- Kinds and sections are CODE: `PackR6Rules.cs:193` (`Kinds`), `:203` (`SafetyKinds`), `:199-200` (`VehicleSections`), `Sections(kind)` `:223-236` (every kind ends with `audit_trail`; a section the caller may not see is absent, not blank, as `incidents`); the vehicle kind is driven by the class block `vehicle_file` (`PacketSafetyKinds.cs:89-97`, visibility `:80-83`: an asset of a class declaring the block, live or disposed, seen with `assets.view` at its site). Formats `readable` and `electronic` (`RecordPacketService.cs:106-111`); routes `GET /packets` and `POST /exports` kind `record_packet`; audit `reporting.packet.created` at request, rights `records.export`.
- F5-REF-66-1: section codes are hard-coded; only record type codes are data. The calculation inputs and results (`RecordPacketService` has no calc section), clocks, extensions and stamps need new gatherers.
- No PDF engine exists (RR21): readable is HTML (ZIP) and electronic is JSON and CSV; the F5 "PDF" wording is a deviation. The cover carries "a list of facts, not a certification" (PEN-48 `CoverSheet`, Fleet `FleetR4VehiclePacket` cover facts).
- F5-REF-66-3: the RPT-17 time limit is an owed check; Run 13 measured only on seeded data. A provisional 60 s budget is measured here (K15).

Design (spec 4.5 and 8.1):
- Kind `appliance`; sections in order: `appliance` (the asset record and cover facts), `revisions` (attribute history: changed and correction rows, old values kept visible, RR3), `transactions` (every transaction and reversal with stamps), `rate_results` (each calculation run with inputs, parameter set code and version, result state, exact and display rate), `restatements` (the restated results with the original beside them), `clocks` (each clock, dates, template version, pauses, extensions), `extensions_submissions` (extension requests and EPA submission records with copies), `leaks_tests` (exceedance records with leaks, initial and follow-up tests, outcome), `inspections` (leak inspections and the schedule start and release records), `plans`, `ald_records`, `certification_stamps` (every stamp found on the packet's records, grouped by person; never the live qualification record), `retirement_disposal`, `retention` (slot anchors, dates, holds), `holds_and_flags`, then `audit_trail`.
- Record type codes per section and the cover facts are data in class `appliance_file`; unknown keys refused at load; a structural test asserts `Kinds` and `Sections` agree.
- Visibility: `records.export` plus `assets.view` at the appliance's site; a section whose record types are hidden from the caller or whose rights are missing is absent, not blank; audited-read record types not created by the caller write `records.packrecord.viewed (via packet)` (as built). Available for a retired or disposed appliance.
- Same-transaction audit `reporting.packet.created` (payload kind, appliance id, section list, formats).

## Design

- No table, no migration, no new route. Code: kind constants, `ApplianceSections`, `ApplianceFileAsync`, gatherers per section (read only), cover facts.
- Retention: a packet is a generated file under the existing export retention; the packet is not a regulated record.
- RS isolation: the appliance id resolves under RLS and site scope; a foreign, unknown, out-of-site or non-appliance asset all give 404 with one body.
- Strings: no "compliant" or "certified" claims.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): when an inspector asks, the file must open on the appliance, not on the system; the packet's order should follow how the questions come: the appliance, the rate, the repairs, who did them [INF].
- Walter (plant engineer lens): five years of additions is a lot of rows; the cover page and a short index matter more than the formats [INF, U].

## Acceptance

### REF-66-AC1: a permitted user retrieves the packet for one appliance, and it is audited (source acceptance)
- **Given** RA-114 (class `refrigerant_appliance`, 5 years of seeded data: 2,000 transactions, 60 rate results, 3 exceedance records, 2 plans, records performed by 12 technicians) and Hannah Pruitt holding `records.export` and `assets.view` at Plant 2
- **When** Hannah requests kind `appliance` in formats readable and electronic
- **Then** the packet contains the 15 sections plus the audit trail in the order of the spec, the readable cover shows the appliance tag, full charge, method, rule set, source-retire date and the line "a list of facts, not a certification", one `reporting.packet.created` row is written in the request's transaction, and the elapsed time is recorded against the provisional 60-second budget

### REF-66-AC2: every rate result with its inputs and any restatement
- **Given** RA-114's rate results where a late entry of 2027-03-01 restated the 2027-03-20 result from "does not exceed" (14.2 percent) to "exceeds" (15.4 percent)
- **When** the packet is read
- **Then** `rate_results` shows each run with inputs, parameter set code and version and the exact and display rate, `restatements` shows the original 14.2 percent beside the restated 15.4 percent with the cause, and `revisions` shows the full-charge `changed` and `correction` rows with the old values visible

### REF-66-AC3: the packet respects permissions
- **Given** Omar Haddad on the technician baseline (view only at Plant 2, record type `epa_submission` hidden from his role), a user with `assets.view` but no `records.export`, and a user with both at Plant 7 only
- **When** each requests the packet for RA-114
- **Then** Omar's packet omits the `extensions_submissions` EPA records section parts he cannot see (absent, not blank) and writes `records.packrecord.viewed` rows only for audited-read records he did not create; the user without `records.export` gets 403; the Plant 7 user gets 404 with the unknown-id body

### REF-66-AC4: certification stamps, not live records
- **Given** Dana Whitfield's Type II stamped on RA-114 records at different dates, and her certificate later renumbered and revoked
- **When** the packet is produced after the change
- **Then** `certification_stamps` lists each stamp as it was on its record (old number, as-at date, basis), never the live qualification record, and a stamp with basis `current` or flag `stamp_unavailable` is shown as such

### REF-66-AC5: retired appliance, other organization and negative control (cross-org)
- **Given** RA-114 retired with source-retire date 2027-05-10, a Bravo administrator, a non-appliance asset PUMP-3 and an unknown uuid
- **When** Hannah requests the packet for retired RA-114, and the Bravo administrator, then anyone, requests packets for RA-114's id, PUMP-3 and the unknown uuid
- **Then** Hannah's packet is produced and its `retention` section shows the 2030-05-10 end for the appliance record; the other three requests are 404 with one identical body; negative control NC1 (Hannah, 200) and NC2 (Bravo requests its own appliance, 200)

### REF-66-AC6: replay, concurrency and format agreement
- **Given** packet request id REQ-5 and a failing audit writer in a second run
- **When** the request is sent five times with REQ-5, two different users request the packet at the same moment, and once with the failing audit writer
- **Then** REQ-5 yields one packet and one audit row, the two users get two packets and two audit rows, the failing writer leaves no packet and no audit row, and in every packet the readable and electronic formats hold the same row counts per section

## Deferred

A PDF format (RR21: no PDF engine; ruling for Owner); the one-minute time limit confirmed with a practitioner (owed human check, K15); the `data_package` kind for EPA data packages (REF-56, R5); an organization-level packet over many appliances (REF-67 reports).

## Resolution note (2026-11-26, Run 14 R6 close)

Resolved; the full-volume check of the appliance packet (a long-lived appliance with its complete transaction and inspection history) is owed; the packet is verified on the E2E world and in integration tests.
