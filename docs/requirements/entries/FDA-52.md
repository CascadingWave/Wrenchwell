---
id: FDA-52
title: "Food audit packet"
module: "Pack D Food F2 (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-52; grounding G5 (FDA-52); Addendum PD29, PD24, PD16; spec R8 3.5, 4.4"
tag: PARTIAL
decisions: ["PD29","PD24","PD16","RC10 of Run 13b","RPT-17","DG4","D10"]
owner-overlap: "FDA-26..33 (R6, R7 contribute the records), FDA-48 (cover facility), FDA-51, FDA-54"
screens: ["reports/packets", "assets/:id (packet action)", "admin/site-file"]
components: ["PacketSectionRules.Kinds instrument","InstrumentSections","SiteFileSections + SiteFilePackHandler.Sections (five Food codes)","class data instrument_file","packet_required_items (food_packet.pack.json)","reporting.packet.created"]
---

# FDA-52 - Food audit packet

## Requirement

One action bundles, for one asset, one instrument, or one facility and date range: work orders, sanitation records, calibration records, corrective actions, lubricant records, review tasks, certificates and the audit trail, in readable and electronic form. Producing it is audited. Acceptance (F2): a packet for one instrument includes every calibration with values and certificates; it carries the facility name and "as of" time. Priority: Should (Pack-1). Source: 21 CFR 117.315(c), 117.320 (citation only); RPT-17, DG4. The wording avoids any claim that the plant is ready for inspection (PD24).

## Grounding

- Packet kinds are a code array (`Retention.Contracts/PackR6Rules.cs:190-193`, re-read); the site file sections are a closed list kept equal to the handler's list by a structural test (`PackR6Rules.cs:230-233`; `Config/PackSettingsPackHandler.cs:25-45`, re-read); no packet-kind CHECK in Sql (grep).
- Safety-kind packets need `records.export` at the record's site and audit `reporting.packet.created` (`Reporting/RecordPacketService.cs:89-91,130,357`, per grounding, not re-read). The appliance packet is the per-asset model (class `appliance_file` block, `PackR6Rules.cs:200-215`).
- No packet carries calibration records today (grounding grep).

## Design

- New kind `instrument` for an asset carrying `measuring_instrument` with sections in order: `instrument`, `calibrations`, `points`, `certificates`, `readings_by_instrument`, `impact_lists`, `corrective_actions`, `review_tasks`, `retention`, `audit_trail`. Class or flag data `instrument_file` names sections and cover facts (flag-keyed fallback for licensee classes, HR17).
- Five Food site-file sections appended to both lists: `food_calibration`, `food_sanitation`, `food_corrective_actions`, `food_lubricants`, `food_reviews`; one row builder serves the instrument packet and the site file.
- Cover: facility name and address, site time zone, as-of instant, range, required items, counts; states it lists records and does not state that any record or practice meets a requirement.
- Rights and budget as the packet engine: foreground at 2,000 rows or fewer, background above, cap refused before the build, 250 MB, 60 s target; unknown, foreign-site and foreign-org instrument all answer the same 404.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): the instrument packet is the one an inspector would ask for [SME]. Calibration lens (Anil Raman persona): values, standard, certificate and the stated limitation of the impact list must all print, so no one reads a gap as a clean result [SME].

## Acceptance

### FDA-52-AC1: packet for one instrument includes every calibration with values and certificates
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, instrument T-101 with three calibration records (one out of tolerance, with a follow-up corrective action) each with points and a certificate file, and Ravi Menon (staff Auditor)
- **When** Ravi builds the instrument packet as of 2027-03-03 10:00
- **Then** the packet lists all three records with occurred-at, performer, standard, tolerance basis and formula text, every point with as-found and as-left, the three certificates with name and hash, the corrective action, the impact-list limitation text, the facility name and address and the as-of time, and `reporting.packet.created` names kind `instrument`

### FDA-52-AC2: the five Food site-file sections and the list-equality rule
- **Given** the Food pack on and the content `site_file` block mapping the five Food sections
- **When** the structural test compares `SiteFileSections` and `SiteFilePackHandler.Sections`, then Ravi builds a site file for Plant 1 for one quarter
- **Then** the two lists are equal, the five sections appear after the existing ones with their records, an unknown section code in a content file is skipped without error, and the packet carries no sentence that says the plant meets a requirement

### FDA-52-AC3: rights, budget and unknown ids (negative)
- **Given** a user without `records.export` at Plant 1, an instrument at another site the requester cannot read, and an instrument with 2,001 rows
- **When** each requests the instrument packet
- **Then** the user without the right and the foreign-site and foreign-org ids get the identical 404 body, the 2,001-row case runs as a background job, and a request over the hard cap is refused before any build

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA52_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
