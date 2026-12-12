---
id: FDA-29
title: "Impact list since last good calibration (pack records, imports, as-of export)"
module: "Pack D Food (FDA)"
priority: Should
phase: run16
slice: "F2"
round: "R6"
status: Deferred
reason: "No Food pack record layout and no outside or imported record carries an instrument field (checked on main 9601c810), so a list of pack and imported records that name the instrument has no structured source; only the core work-order list exists. Needs layout fields, an import template column and a link first; F2 Q1 (where monitoring records live) is open. Effort M to L. Stays deferred."
source: "F2 file row FDA-29 (REG 117.150(a)(2)(iii), (iv); SME:AR, WF; CG6; Q1); Run 15 entry FDA-29; grounding Run 16 G4 section 6; Addendum PD26, PD30; Run 16 scope section 1 L"
tag: NET-NEW
decisions: ["PD26", "PD30", "PEN-45", "RS-R6-3"]
owner-overlap: "FDA-26 (calibration record), FDA-33 (instrument named on reading steps, built), FDA-53 (outside and imported records, built), FDA-28, FDA-52 (instrument packet prints the stored limitation text)"
screens: ["inventory/calibration/:id (impact list)"]
components: ["not built"]
---

# FDA-29 - Impact list since last good calibration (DEFERRED)

Status: Deferred in Run 16 (optional round R6, verdict STAY DEFERRED). No code, no migration, no acceptance cases in this run.

## Requirement
From the last in-tolerance calibration to the out-of-tolerance finding, list every record that names the instrument (inspection steps, checklists, imported monitoring records, FDA-33) with date, product and lot code where stored; exportable with the "as of" time; a tool for the person who evaluates affected food, not a conclusion. Should (Pack-2).

## What is already built (do not rebuild)
The core impact list for work orders (`Inventory/CalibrationService.cs:692-727`: closed orders listing the instrument as an asset plus orders whose reading steps name it, since the last good calibration), the limitation text (`ImpactLimitation`, `:134`), the packet text (`Food/FoodR8Packet.cs:84-85`: "records that do not name the instrument are not covered"), the instrument named on reading steps with the overdue notice (FDA-33, Run 15 R7).

## Evidence for the deferral (re-read, G4 section 6)
- No layout of the Food pack (`food_broken_part`, `fda_corrective_action`, `fda_correction`, `fda_record_review`, `fda_outside_record`, `fda_imported_record`) has a field or entry field naming an instrument; outside and imported records hold location, owner, reference, source system, original date, description and payload text only.
- Without a structured instrument reference the pack and imported part of the list could only be a free-text match, which gives false comfort or false matches. The existing list gains nothing from an as-of stamp alone.

## What would be needed (for a later run)
An `instrument_asset_id` style field on the pack record layouts and entry kinds that take readings, a column and validation in the `food_outside_records` import template, a link kind to `app.asset`, then the extended list with the DB-clock as-of time, CSV and JSON export through the export service, and the fixed notice "Records that do not name the instrument are not covered. This list is a tool, not a conclusion." shown even when empty.

## SME lens notes
AI persona lenses, not experts; no compliance sign-off. QA lens: an empty list gives false comfort when records do not name the instrument, so the warning is always shown [SME].

The orchestrator lists the row at Gate 5 under deferred items with the reason above.
