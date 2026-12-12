---
id: FLT-14
title: "Each unit of a combination is its own vehicle; coupling read as of a date"
module: "Pack B Fleet (FLT)"
priority: Should
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-14 (F4-B, FG4); grounding G1 (FLT-14)"
tag: REUSE
decisions: ["FLD7", "Run 13 Addendum FL2", "PEN-41"]
owner-overlap: "PEN-41 (asset coupling, built), AST-02 (parent), FLT-23 (DVIR lists coupled units, R2), FLT-35 (own periodic inspection per unit, R3), FLT-57 (who may record a coupling)"
screens: ["Asset detail couplings panel (existing)", "Fleet vehicles (lazy route fleet/vehicles)"]
components: ["AssetCouplingService (PeriodsAsync, new as-of read)", "GET /assets/{id}/couplings?on= (new read)", "config_lists fleet_coupling_kinds"]
---

# FLT-14 - Each unit of a combination is its own vehicle; coupling read as of a date

## Requirement

**Each unit of a combination is its own vehicle.** A tractor, a semitrailer, a full trailer and a converter dolly are each a vehicle record, each with its own periodic inspection and file. A trailer can be coupled to different tractors over time; the pack records a coupling (unit A with unit B, from and to) so a DVIR for a combination lists every unit, and the coupling is not a parent-child link. **CORE GAP FG4** (AST-02 has a parent but no changing coupling).

Priority (F4 file): Should (Pack-1)

Source (F4 file): REG [V] 396.17(a) (each vehicle in a combination, including a converter dolly, must be inspected); 396.11(a)(2)(i); SME:TB

Open question (F4 file): How do customers record dollies and pup trailers today?

## Grounding

Tag: REUSE. FG4 is built (PEN-41, M100): a coupling record with periods, never a parent link. One small read is additive: the units coupled on a given date, offered to the DVIR screen (R2). The pack supplies the coupling kinds as data.

- `app.asset_coupling` (`M100_CouplingValidityChecklistsHooks.sql:24-56`): pair stored once, `started_on`, `ended_on`, `coupling_kind_value_id`, `note`; periods of one pair never overlap (`ctrg_asset_coupling_no_overlap`); an asset can have several partners at once.
- `Assets/Couplings.cs:21-131` (start, end, correct; audit `assets.coupling.started/.ended/.corrected`); "never writes parent_asset_id" (`:14`); `PeriodsAsync` `:133`; routes `R6Endpoints.cs:27-37` `assets.edit` and view; needs `assets.edit` at both assets' sites (`:12-13`).
- A DVIR can link every unit: `app.pack_record_link` with `link_kind` asset and a `role` (`M113_PackRecordLinksEntries.sql:36-46`).
- Kinds come from a config list (`Couplings.cs:60-61`); packs create lists by `config_lists` (`PackConfigLists.cs:26`).
- Each unit is an asset of the vehicle class with its own PMs and inspections; a converter dolly is just another asset.

F4- findings:
- F4-FLT-14-1: F4 and its section 8 say the core has no changing coupling; it was built in Run 9 (PEN-41). Tagged REUSE.
- F4-FLT-14-2: periods are dates (`started_on`, `ended_on`), not instants; on a changeover day both the old and the new partner cover the date. The read returns both and says so; the driver confirms the units at the DVIR (R2).
- F4-FLT-14-3: coupling needs `assets.edit` at both sites, so a yard driver on the baseline Operator and Driver role cannot record one; they can read it (`assets.view`). Recording stays with a supervisor role (FLT-57 template `fleet_vehicle_editor`).

## Design

- Data: `config_lists` item `fleet_coupling_kinds` with values "Tractor and semitrailer", "Truck and full trailer", "Semitrailer and converter dolly", "Other" (structure only, `starter: true`, citation "none stated").
- Read: `GET /assets/{id}/couplings?on=<date>` (additive, `assets.view` at the asset's site) returns `{asOf, units: [{assetId, tag, companyNumber, kindValueId, startedOn, endedOn, changeoverDay}], note}` using `AssetCouplingService.PeriodsAsync`; a period covers `startedOn` through `endedOn` inclusive; `changeoverDay` is true when the pair has a period ending or starting on the date. Date defaults to the site's local today. An external-account asset returns none (as built).
- Nothing else changes: recording, ending and correcting a coupling keep `assets.edit` and their events; `parent_asset_id` is never written.
- Audit: existing `assets.coupling.started/.ended/.corrected`; the new read writes no audit row. Retention: coupling rows as built. RS: isolation (the read resolves ids under RLS and the site scope).
- Screens: couplings panel on asset detail (existing) shows the kind from the new list; Fleet vehicles list adds a "coupled now" column from the read.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a dolly is the unit everyone forgets; if it is its own vehicle with its own file it gets its own inspection date like everything else [INF].
- Rosalie Thibodeaux [SME]: trailers swap tractors in the yard three times a day; the app must offer the units, not make the driver type them, and let the driver untick one [INF, U].

## Acceptance

### FLT-14-AC1: each unit is its own vehicle and the coupling is not a parent link (source acceptance)
- **Given** organization Alpha, class Vehicle, tractor T-101, semitrailer TR-220 and converter dolly DL-3, all saved as vehicles
- **When** on 2027-03-01 Hannah Pruitt (`assets.edit` at Depot North) starts a coupling T-101 with TR-220 kind "Tractor and semitrailer" and a second coupling TR-220 with DL-3 kind "Semitrailer and converter dolly"
- **Then** each unit keeps its own asset record, PM schedule and inspection history, `parent_asset_id` is null for all three, and `assets.coupling.started` is written twice in the same transactions

### FLT-14-AC2: trailer coupled to different tractors over time, read as of a date
- **Given** TR-220 coupled to T-101 from 2027-03-01 to 2027-03-10 and to T-205 from 2027-03-10
- **When** a reader asks `GET /assets/{TR-220}/couplings?on=2027-03-05`, `?on=2027-03-10` and `?on=2027-03-20`
- **Then** the answers list T-101 only; T-101 and T-205 with `changeoverDay` true; and T-205 only, with DL-3 listed in each answer while its period is open

### FLT-14-AC3: overlap and permission (negative)
- **Given** the periods above and Omar Haddad on the baseline Operator and Driver role at Depot North
- **When** Hannah starts a second coupling T-101 with TR-220 from 2027-03-05, and Omar tries to start a coupling T-205 with TR-300
- **Then** the first is refused by the existing overlap rule (409, same message as built), the second is 403 (`assets.edit` missing); Omar's `GET` of TR-220 couplings is 200

### FLT-14-AC4: isolation with negative control
- **Given** TR-220 in Alpha at Depot North, an administrator of Bravo, and an Alpha user who holds `assets.view` only at Depot South
- **When** each calls `GET /assets/{TR-220}/couplings?on=2027-03-05` and `POST /assets/{TR-220}/couplings`
- **Then** both get 404 with the same body and see no partner tag; a coupling between an Alpha asset and a Bravo asset id is 404; negative control NC1 (Omar at Depot North reads, 200) and NC2 (Hannah starts a coupling, 200)

### FLT-14-AC5: audit, concurrency and a coupling kind from the pack list
- **Given** the pack list `fleet_coupling_kinds` and two supervisors ending the same coupling at the same time
- **When** both send `POST .../couplings/{id}/end` with `endedOn` 2027-03-10
- **Then** one succeeds and writes one `assets.coupling.ended` row, the other gets the existing 409, and a coupling started with a kind value id that is not in the pack list or the core list is 422

## Deferred

The DVIR listing and the unit prefill on the DVIR screen are built by FLT-23 (R2); the periodic inspection per unit by FLT-35 (R3). Coupling in the field by a yard driver is not granted (FLT-57 keeps `assets.edit` with the supervisor).
