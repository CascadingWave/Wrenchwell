---
id: HCF-40
title: "Surveyor packet site_file with cover sheet"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-40 (RPT-17, PLT-24, PLT-31, DG4); grounding G4 (HCF-40); Run 13b Addendum HR24, HR27"
tag: PARTIAL
decisions: ["HR24", "HR27", "HR25", "HR26", "PEN-48", "FL22", "RR21"]
owner-overlap: "HCF-34, 35, 37, 38, 39, 41, 42 (sections), R1 to R3 types (impairment, test, door round, edition, waiver), HCF-47 (wording), Run 14 REF-66 (pattern), Run 13 FLT-50 vehicle packet"
screens: ["Site page: Surveyor packet action", "Packet request dialog (existing, from, to)", "Packet viewer and progress (existing)"]
components: ["PacketSectionRules.Kinds (Retention.Contracts/PackR6Rules.cs:193,225)", "RecordPacketService (Reporting/RecordPacketService.cs:48)", "ISiteFilePacketSections (new, modelled on AppliancePacketContracts.cs:13)", "CoverSheetBuilder (Reporting/CoverSheet.cs:22)", "PackRecordItemFinder site branch (Retention/R7PackRecordHooks.cs:54)", "class block site_file"]
---

# HCF-40 - Surveyor packet site_file with cover sheet

## Requirement

**Surveyor packet.** One action builds a packet for a site and date range: current fire control plan revision and review dates; agency inspection records with certificates; impairment records with durations, responses, restoration sign-offs and fire watch logs; life-safety test records by asset class; door check records and exceptions; code edition and waiver records. A cover sheet lists what is missing, expired or overdue. The packet is read-only, includes the audit trail of each record, is audited when produced and respects the caller's permissions.

Priority (F6): Must (Pack-1). Source (F6): RPT-17, PLT-24, PLT-31; DG4. The time limit is an owed practitioner check.

## Grounding

Tag: PARTIAL. F6 gap HG7 is stale: the cover sheet is built (`Reporting/CoverSheet.cs:22`, statuses present, expired, missing `:24-47`, facts footer `:24`; items from `app.packet_required_item`, manifest `packet_required_items`, materialised `Retention/R7PackRecordHooks.cs:103-115`, kinds record, latest_passing, count, flag `Data/HandWritten/Run13FleetR4.cs:38`; an item with no finder reads missing `:20`; empty cover for external accounts `:111`). The packet engine is built: `Reporting/RecordPacketService.cs:48` (ZIP, cover first, manifest hashes, audit, retention stamp, requester-only), kinds `PackR6Rules.cs:193` (11 kinds), contributor pattern `Reporting.Contracts/AppliancePacketContracts.cs:13`, request has From, To, Cover (`Exports.Contracts/ExportContracts.cs:4`). Gap: the `record` finder resolves only subjects `asset` and `work_order` (`R7PackRecordHooks.cs:80-88`); a site subject would read every item missing. No site-level packet exists (not found by `site_file|site packet`).

## Design

- Kind `site_file` in `Kinds` and `SafetyKinds`; rights: `records.export` at the site; one site per packet; formats readable (HTML in ZIP) and electronic (JSON, CSV); no PDF (RR21).
- Sections in order (codes are code, record types are data in class block `site_file`): `plan`, `plan_checklists`, `agency_inspections`, `agency_findings`, `impairments`, `life_safety_tests`, `door_rounds`, `door_exceptions`, `editions_and_waivers`, `outside_party_reports`, `retention`, `holds_and_flags`, `audit_trail`. A section the requester may not see is absent, not blank. A structural test asserts Kinds and sections agree.
- `ISiteFilePacketSections` contributor interface (record type codes, required permission, `GatherAsync(SiteFilePacketRequest)`); the generic pack-record gatherer is preferred, contributors only for non-pack tables.
- Cover: `packet_required_items` for record type `site`; `PackRecordItemFinder` gets a `site` branch (pack records whose `location_node_id` is in the site's tree, requester visibility unchanged); NEW fourth status `overdue` through `due_through_field` (next due date before AsOf and no later record). Footer stays the fact statement. Packet title: site, range, "records on file", plus the HCF-06 notice version.
- Performance and size: foreground only at 2,000 rows or fewer (15 s budget); above that 202 and the background job with `sections_done` and `sections_total`; provisional 60 s for three years at one 200-bed site (1,500 test results, 60 impairments, 40 findings, 1,000 door results, 30 certificate files); sections paged 500 rows by keyset; ZIP hard cap 250 MB, refused before build with 422 `packet_too_large`; one read-transaction snapshot at AsOf.
- Audit: `reporting.packet.created` in the request transaction (kind, site, range, sections, formats); `records.packrecord.viewed (via packet)` for audited-read types as built; `reporting.packet.refused` on too large or out of scope.
- Tenant: foreign or out-of-scope site is 404 with the unknown-id body (no site name leak); pickers and lists show only visible sites. M311 (progress column, kind CHECK) is CONDITIONAL.

## Acceptance

### HCF-40-AC1: A permitted user builds a complete packet
- **Given** Main Hospital with a fire control plan (rev 4, review 2027-02-01), agency record AGY-2026-0113 valid through 2027-10-31, 3 closed impairments (one over limit with fire watch response), 24 test results across 6 classes, 20 door round results, and Hannah Pruitt holding `records.export` at Main Hospital
- **When** Hannah requests kind `site_file` for 2026-01-01 to 2026-11-27 in readable and electronic
- **Then** the packet holds the 12 sections plus the audit trail in order, the cover shows every item present, the title carries the applicability notice and "records on file", one `reporting.packet.created` row is written in the request transaction, and readable and electronic counts agree

### HCF-40-AC2: The cover lists missing, expired and overdue items
- **Given** Annex Clinic with no agency certificate, a certificate that expired 2026-09-30, and a quarterly life-safety test whose next due date was 2026-09-01 with no later record
- **When** Hannah requests the packet for Annex Clinic
- **Then** the cover says "no agency certificate on file" or "expired 2026-09-30" and "test overdue since 2026-09-01" as facts, with the footer "a list of facts", and no verdict word

### HCF-40-AC3: Permissions: absent not blank, and no export right
- **Given** Omar Haddad on the technician baseline with the type `hcf_agency_finding` hidden, a user with view but no `records.export`, and a user with both at North Annex only
- **When** each requests Main Hospital's packet
- **Then** Omar's packet omits the findings section (absent, not blank); the user without export gets 403; the North Annex user gets 404 with the unknown-id body

### HCF-40-AC4: Cross-org: foreign site, unknown site, negative control
- **Given** Bravo's administrator and an unknown uuid
- **When** each requests the packet for Alpha's Main Hospital id
- **Then** 404 with one identical body that never names the site; NC1: Hannah for Main Hospital 202 or 200; NC2: Bravo's administrator for Bravo's own site 200

### HCF-40-AC5: Background build with progress above the foreground threshold
- **Given** a site seeded with 3 years of records (1,500 test results, 60 impairments, 40 findings, 1,000 door results, 30 certificate files)
- **When** Hannah requests the packet
- **Then** 202 with an export id, the status read shows `sections_done` rising to `sections_total` (11 of 11), the packet is ready, the elapsed time is recorded against the 60-second provisional budget (ceiling 5 minutes), and no section read exceeds 500 rows per page

### HCF-40-AC6: Size cap refused before the build
- **Given** a seeded site whose attachments total 300 MB
- **When** Hannah requests the whole range
- **Then** 422 `packet_too_large` before any build with the narrower range advice, one `reporting.packet.refused` row, no partial file

### HCF-40-AC7: Replay, concurrency and changing sources
- **Given** operation id REQ-5, and a certificate replaced while a build runs
- **When** REQ-5 is sent five times, two users build at once, and the replacement happens mid-build
- **Then** one packet and one audit row for REQ-5; two independent packets for two users; the finished packet reflects one consistent AsOf snapshot with matching manifest hashes

### HCF-40-AC8: Wording
- **Given** the generated HTML, JSON and CSV of AC1
- **When** the wording scan runs
- **Then** none of compliant, complies, compliance status, passed survey or a score appears; the notice text avoids them even when negated

## Deviations and open points

Spec section 13 items 1, 2, 5, 7 apply: 404 for a foreign site (and empty lists), `overdue` as a fourth cover status, M311 conditional, provisional budgets.

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
