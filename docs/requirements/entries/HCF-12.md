---
id: HCF-12
title: "Emergency power and lighting coverage list"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-12 (REG [V] 482.41(a)(1); CORE AST-01, AST-12, PEN-40; SME:WF; LENS); grounding G2 (HCF-12); Addendum HR4"
tag: PARTIAL
decisions: ["HR4", "HR1", "S4", "PEN-40"]
owner-overlap: "HCF-11 (battery lamp and source asset classes), HCF-43 (controlled-area location flag, R3), HCF-40 (packet, R4)"
screens: ["Emergency supply marking list and form (healthcare/emergency-supply)", "Report: Emergency supply coverage"]
components: ["record type hcf_emergency_supply and layout (content)", "report source pack_emergency_supply (code)", "report definition (content)"]
---

# HCF-12 - Emergency power and lighting coverage list

## Requirement

A location can be marked "emergency power and lighting supplied: yes, no, unknown", with the supplying source asset. Starter location types name the areas the source lists (operating, recovery, intensive care, emergency rooms, stairwells). A report lists each such location with its status; a location marked "no" must list at least one battery lamp or flashlight asset, else the report flags it. The report says "per the customer's own marking"; the product cannot see the electrical system.

Priority (F6): Should (Pack-1).

## Grounding

Tag: PARTIAL. HG2 is largely stale (Run 9 PEN-40 built location flags); the tri-state marking, the source link and the report are net-new.
- Built: `app.location_pack_flag` (M097:129-150), `pack_flag_definition.applies_to` (M097:9), `Locations/LocationFields.cs` (`SetPackFlagAsync`, person-only, refusal `locations.packflag.refused`), routes `Api/Endpoints/PeopleAccessR4Endpoints.cs:98,100`; location custom fields `Config/CustomFieldService.cs:21`.
- Limits (G2): a flag is two-state; a pack cannot provision a location field (`Work/PackCustomFields.cs:15` ships work order fields only); no effective-dated location attribute value path (`Assets/AttributeValues.cs` reads the asset subject only); no asset-reference kind on a flag or custom field; no `location_types` manifest key (`Locations/LocationTypeService.cs` is tenant admin only).
- Pack record field kinds `choice`, `asset_ref`, `list` exist (`PackManifestValidation.cs:21`). Pack report sources are CODE (`Reporting/PackReportingHandlers.cs:118`); no generic "locations missing X" source.

## Design

- Record type `hcf_emergency_supply` (HR4; regulated false, one open record per location, change by addendum): fields `location` (location node, required), `supply` choice `yes|no|unknown` (no default, required), `source_asset` asset_ref (class must be in the life-safety group), `battery_lamps` list of asset_ref, `note`. The record links to the location by `pack_record_link` (M113:29). Starter location types are suggestions in help text (no new manifest key); the licensee uses its own location types.
- Report source `pack_emergency_supply` (code; registered like `PackFleetBoard`) with report definition "Emergency supply coverage": columns location, type, status, source asset, lamps, finding; findings are "supply source missing" (yes with no source asset), "no lamp listed" (no with no battery_lamp asset), "not marked" (location of a flagged type with no record) and "unknown". Title and footer say "per the customer's own marking". Never "compliant" (HR27).
- Rule: layout `required_when` makes `source_asset` required nowhere (the report must be able to flag the gap; refusing the save would hide it, and D4).
- Audit: `pack_record.created` and addendum events. Permissions: `pack_records.create/view` at the location's site. Foreign location or asset ids answer 404; an asset from another org is rejected with the same 404.
- No migration.

## Acceptance

### HCF-12-AC1: yes without a source appears under "supply source missing" (source acceptance)
- **Given** Alpha, Plant 1, location "ICU Bed Bay 2" and an `hcf_emergency_supply` record `{supply: yes, source_asset: none}`
- **When** `GET /reports/pack_emergency_supply?site=Plant1`
- **Then** the row for "ICU Bed Bay 2" shows finding "supply source missing" and the report footer reads "per the customer's own marking"

### HCF-12-AC2: no without a battery lamp is flagged; with one it clears
- **Given** location "Stair B" marked `no`, no lamps
- **When** the report runs, then Ines adds asset "Flashlight cabinet 3" (class Battery lamp) in `battery_lamps` by addendum, and the report runs again
- **Then** first "no lamp listed", then no finding; the first record is not edited, the addendum is visible

### HCF-12-AC3: unknown is explicit and has no default (negative)
- **Given** a new form for location "Recovery 1"
- **When** the user saves with `supply` blank
- **Then** 422 `supply` required; choosing `unknown` saves and the report row reads "unknown"; the product never writes `yes` on its own

### HCF-12-AC4: source asset must be a life-safety asset in the same org
- **Given** a Bravo asset "Generator G1" and an Alpha user
- **When** the Alpha user submits `source_asset` = the Bravo asset id
- **Then** 404 same body as an unknown id; control: an Alpha emergency power source asset is accepted

### HCF-12-AC5: cross-organization report isolation
- **Given** Alpha and Bravo each with markings
- **When** a Bravo user runs the report
- **Then** only Bravo rows return; Alpha's location names never appear

### HCF-12-AC6: concurrency and replay
- **Given** two users marking "OR 3" at the same time
- **When** both create (different operation keys), and one resends 3 times
- **Then** the second sees one open record exists and is told to add an addendum (409 `record_exists`); resends return the first record; one audit row per write

## Deferred

By room, zone or panel granularity (F6 open question); location types as shipped starters (help text only, no manifest key). Electrical state is never read.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. One battery_lamp asset_ref (F1529: the field kinds have no asset list); the finding "not marked" is not built (F1528: no location type is flagged by the pack).
