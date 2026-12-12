---
id: FDA-48
title: "Facility and product identity"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-48; grounding G5 (FDA-48); Addendum PD1; spec R8 3.3"
tag: PARTIAL
decisions: ["PD1","AST-05 snapshot","DH9","PD16"]
owner-overlap: "FDA-46, FDA-52 (packet cover), FDA-26 (R6 calibration fields), FDA-39 (R7 product and lot fields)"
screens: ["food/records/:type/:id (print)", "inventory/calibration (export)"]
components: ["PackRecordPrintView facility fields","calibration CSV appended columns (Food sites only)","product_code and lot_code optional layout fields","site time zone rendering"]
---

# FDA-48 - Facility and product identity

## Requirement

Every pack record and every export shows the facility name (and location where needed) and the date and time. Where relevant, product and lot code are fields on the record and stay blank when not relevant. Acceptance (F2): an export of a calibration record shows facility name, date, time, performer; a corrective action offers product and lot fields. Priority: Must (Pack-1). Source: 21 CFR 117.305(f)(1), (f)(2), (f)(4) (citation only); AST-05.

## Grounding

- The print view carries the ORGANIZATION as entity and no site name (`Retention/PackRecordPrintService.cs:51-58`, re-read); packets carry the site name and an as-of (`Reporting/PacketSafetyKinds.cs:775,780` per grounding, not re-read).
- `SiteDetail` has address lines, city, region, postal code, time zone (`Tenancy.Contracts/TenancyContracts.cs:25`, re-read).
- The calibration export is `CalibrationService.ExportCsvAsync` (per grounding `:160`, not re-read).

## Design

- `PackRecordPrintView` gains optional `FacilityName`, `FacilityAddress`, `OccurredAtSite`, `RecordedAtSite`, `PerformerNamePrinted`; filled only when the record type's pack is `food` (other packs unchanged).
- Calibration CSV appends `facility_name`, `facility_address`, `occurred_at_site`, `recorded_at_site`, `performer` at the end, only when the Food pack is on at the instrument's site; existing column order never changes.
- Product and lot: optional text layout fields (1..120) on corrective-action and lubricant layouts (owned by R5 and R7; the quality test asserts they exist and are optional). Blank when not relevant, never zero.
- All instants render in the site's time zone with the zone name.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): an inspector's first question is which plant and when; the facility line must be on the page itself [SME]. Calibration lens (Anil Raman persona): export times in site time, not UTC [SME].

## Acceptance

### FDA-48-AC1: calibration export shows facility, date, time, performer
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, an approved calibration of instrument T-101 performed by Tom Becker at 2027-03-02 14:00 and Aisha Khan with `inventory.view`
- **When** Aisha exports the calibration list as CSV
- **Then** the existing columns are unchanged in order, and the appended columns show "Cedar Valley Foods - Plant 1", the site address, occurred-at "2027-03-02 14:00 CST", recorded-at in site time and performer "Tom Becker"

### FDA-48-AC2: print view of a Food pack record names the facility
- **Given** a corrective action record at Plant 1 with optional product and lot fields filled "Dough batch" and "L-2027-014"
- **When** Aisha opens the print view
- **Then** the page shows the organization as entity and a separate facility line with the address, the occurred-at and recorded-at in site time, the performer, and product and lot; a record with both fields blank prints no product or lot line

### FDA-48-AC3: other packs and non-Food sites are unchanged (negative control)
- **Given** a Healthcare pack record and the same calibration list at a site where the Food pack is off
- **When** each is printed or exported
- **Then** the Healthcare print has no facility line added and the CSV has no appended columns; no request fails

### FDA-48-AC4: facility data does not cross tenants
- **Given** Nadia Cole (Administrator of organization Bravo) with a site of the same name "Plant 1" and a different address
- **When** Nadia prints and exports a record of Alpha by id, then her own
- **Then** Alpha's record is 404 (same body as unknown); her own shows her own facility and address; control: Aisha sees Alpha's facility

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA48_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
