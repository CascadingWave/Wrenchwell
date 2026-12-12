---
id: PEN-41
title: "Changing coupling between assets (effective-dated pair link)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-41; CG-33; F4 FG4; FLT-14; grounding K5.md section PEN-41"
tag: NET-NEW
decisions: ["PK7", "PK12", "Addendum D19", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "AST-02 (parent link stays unchanged), PEN-16 (appliance retire anchor, PK7), PEN-31 (Operator sees status only), RecordTimeline read, asset detail, AST-15 retire"
screens: ["Asset detail: Couplings panel and add-coupling dialog (existing asset detail pattern, no new screen)"]
components: ["AssetCouplingService (Assets module, new)", "RecordTimeline (extended read)", "app.asset_coupling"]
---

# PEN-41 - Changing coupling between assets

## Requirement

Full source text: "**Changing coupling between assets.** An effective-dated link (start, end) joins two assets that move together, for example a trailer and a tractor. Each shows the other's history for the period. It is separate from the parent link (AST-02)" Priority: Should (Later). Source: CG-33; F4 FG4; FLT-14. Open question: PK7.

Decision PK7 (accepted): a refrigeration appliance is its own asset (HVAC pack) linked to the vehicle by this coupling link; the appliance record's retention runs from its own retire event, not the vehicle's disposal date.

## Grounding

Tag: NET-NEW. REUSE: the asset table and its composite keys, the existing parent link `app.asset.parent_asset_id` (left untouched), the record timeline read, the asset detail screen, the `btree_gist` range-exclusion pattern. NET-NEW: the pair table, the overlap guard, the coupled history read.

- `app.asset.parent_asset_id` with `ck_asset_no_self_parent`, `fk_asset_parent_asset_id`, `ix_asset_parent` (M008 generated:107, :350, :400, :455): a hierarchy link with no dates (K5.md PEN-41).
- `app.asset_transfer` (M008:180) is a site transfer, not a pair link (K5.md).
- No coupling, asset_link or effective-dated pair table exists (K5.md searched: coupling, coupl, asset_link, AssetLink, asset_relation, trailer, effective_from on assets).
- Range-exclusion precedent: `ck_role_assignment_range` (M004:441) and an `EXCLUDE USING gist` already in M053_Planning.sql; `btree_gist` is already created in M006 controls, so no new extension is needed (conventions.md section 1 and the migration folder).
- Timeline read is asset-id keyed: `RecordTimeline.cs` (K5.md SAF-41b).

SAF findings:
- SAF-41a: K says the link is "separate from the parent link (AST-02)"; AST-02 is a hierarchy with an optional parent, so the two are compatible. This entry never reads or writes `parent_asset_id`.
- SAF-41b: showing "each the other's history" needs the record timeline, which is keyed by one asset id. The read is extended to take the partner asset and the coupling dates (see Design).
- Writer finding (conflicts with the grounding design hook, no conflict with a ruling): the hook proposed "no overlap per asset". PK7 requires a refrigeration unit coupled to a trailer while the trailer is also coupled to a tractor, so one asset must be able to hold two couplings at once with different partners. The guard is therefore "no overlap per pair", not "per asset".

## Design

Approach (D19: additive table, deterministic code, no pack branch).

New table `app.asset_coupling` (new migration, number assigned at build). Recipe of M080: composite PK (org_id, id), UUIDv7 CHECK, `fk_asset_coupling_org_id`, FORCE RLS with policy `ww_tenant_isolation`, REVOKE ALL FROM PUBLIC, grants SELECT, INSERT, UPDATE (no DELETE), triggers `tg_bump_row_version`, `tg_reject_delete` (WW002), `tg_reject_truncate`, `tg_immutable_keys('org_id','id','asset_lo_id','asset_hi_id')`.

Columns: `org_id`, `id`, `asset_lo_id uuid`, `asset_hi_id uuid` (the pair stored in sorted order so (A,B) and (B,A) are the same pair; `ck_asset_coupling_order CHECK (asset_lo_id < asset_hi_id)` also refuses coupling an asset to itself), `started_on date NOT NULL`, `ended_on date NULL`, `coupling_kind_value_id uuid NULL` (optional label from a configurable list, for example "tows", "carries"), `note text`, `ended_reason text`, standard audit columns. FKs: `(org_id, asset_lo_id)` and `(org_id, asset_hi_id)` to `app.asset (org_id, id)`. `ck_asset_coupling_range CHECK (ended_on IS NULL OR ended_on >= started_on)`. Guard: `ex_asset_coupling_pair_overlap EXCLUDE USING gist (org_id WITH =, asset_lo_id WITH =, asset_hi_id WITH =, daterange(started_on, ended_on, '[]') WITH &&)` (an open coupling has an unbounded upper end). Indexes on each FK.

Service `AssetCouplingService` in the Assets module (extension of an existing module, no new project): start, end, correct, list for an asset. Rules: both assets must exist in the caller's organization and be visible to the caller; neither may be retired or disposed at `started_on`; `started_on` may not be later than the local date at the acting site (422 `coupling_start_in_future`); an overlapping coupling for the same pair is refused with the existing dates named. `parent_asset_id` is never touched.

Coupled history: `GET /assets/{id}/timeline` gains `includeCoupled=true`. For each coupling of the asset, the partner's timeline entries whose occurred-at local date lies within [started_on, ended_on or today] (compared in the viewing asset's site time zone) are returned with `via_coupling = partner asset tag`. Entries the viewer may not see (partner at another site the viewer has no area right on, or an area the viewer lacks) are omitted with no count and no placeholder (oracle-free, D14 spirit). The partner's history outside the coupling period is never shown through the link.

Endpoints (permission area.verb reused, no new verb): `POST /assets/{id}/couplings` (`assets.edit`, caller needs edit on both assets' sites), `PUT /assets/{id}/couplings/{couplingId}/end` (`assets.edit`), `PUT /assets/{id}/couplings/{couplingId}` correct dates or note with a reason (`assets.edit`), `GET /assets/{id}/couplings` (`assets.view`). Error codes: `coupling_overlap` (409), `coupling_self` (422), `coupling_start_in_future` (422), `asset_not_couplable` (422), `asset_not_found` (404, the same answer for a missing, other-organization and out-of-site asset).

Audit events (same transaction, `IAuditWriter`; constants in the Assets module Events class and `docs/audit/event-catalog.md`): `assets.coupling.started`, `assets.coupling.ended`, `assets.coupling.corrected` (old and new dates and the reason).

Retention record type: `asset_coupling`, trigger event `created`, `purge: false`, registered in `system-seed.json`; a catalog row in `SchemaCatalogExtras`. Export: a new table with `org_id` is exported by the complete tenant export automatically (no exclusion requested). Legal hold and the audit packet come from the core once the type is registered.

Thin admin screen: none new. The asset detail gets a Couplings panel (partner, started, ended, an End action, an Add dialog) on the existing detail pattern; the timeline gets a "Show coupled history" toggle. Lazy string file entry only; no initial-bundle growth (D27).

Protected attributes: none. AI cannot start or end a coupling in this run (no AI path to asset writes is added; stated for D30).

RS: tenant isolation (new tenant table, FORCE RLS, isolation scenario below) and retention and export (new record type, default no purge). No role or signature change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Terrence Boudreaux [SME]: a trailer moves between tractors weekly; the inspection history a roadside officer asks for is "which tractor was on this trailer that day", so the dates must be to the day and survive a correction with a reason [INF].
- Colette Landry [SME]: the refrigeration unit on a trailer must keep its own record when the trailer is sold; that is why coupling is a link and not a parent (PK7) [SME].

## Acceptance

### PEN-41-AC1: a coupling joins two assets for a period and each shows the other's history

- **Given** tractor T-114 and trailer TR-208, both at the Baton Rouge yard (time zone America/Chicago), with a work order on TR-208 completed 2026-03-12 and another completed 2026-03-20
- **When** a fleet supervisor starts a coupling between T-114 and TR-208 with started_on 2026-03-10 and ended_on 2026-03-15
- **Then** the timeline of T-114 with coupled history on shows the 2026-03-12 order marked "via TR-208", does not show the 2026-03-20 order, the timeline of TR-208 shows T-114's events for the same dates only, and neither asset's parent asset is changed

### PEN-41-AC2: overlap on the same pair is refused; another partner is allowed

- **Given** an open coupling between T-114 and TR-208 started 2026-03-10, and refrigeration unit RU-33 (its own asset)
- **When** a second coupling between TR-208 and T-114 is started 2026-03-12, and separately RU-33 is coupled to TR-208 from 2026-03-10
- **Then** the first is refused with 409 "These assets are already coupled from 2026-03-10; end that coupling first." and no row is stored, and the RU-33 coupling is accepted, so TR-208 holds two couplings with different partners (PK7)

### PEN-41-AC3: invalid input is refused with the exact message

- **Given** assets T-114, TR-208 and a retired asset TR-100 (retired 2026-01-31)
- **When** a user couples T-114 to itself, then couples TR-100 from 2026-03-10, then sets ended_on 2026-03-01 on a coupling that started 2026-03-10, then sets started_on later than today's site date
- **Then** the answers are 422 `coupling_self` "An asset cannot be coupled to itself.", 422 `asset_not_couplable` "A retired or disposed asset cannot be coupled.", 422 for the end date "The end date cannot be before the start date.", and 422 `coupling_start_in_future` "The start date cannot be in the future."; nothing is stored

### PEN-41-AC4: tenant isolation with a negative control

- **Given** organization A with a coupling between T-114 and TR-208 and organization B with its own assets
- **When** a user of B requests `GET /assets/{T-114 id}/couplings`, `PUT .../end` on A's coupling id, and posts a coupling naming A's asset id; and, as the control, a user of A with edit right at only the Baton Rouge yard tries the same on a trailer at the Shreveport yard
- **Then** each B request answers 404 `asset_not_found` with the same body as an id that never existed and B sees no coupled history rows; the out-of-site A user gets the same 404 for the Shreveport trailer; control (NC1_ and NC2_ in the isolation class): the owner context reads and writes A's own coupling and is not refused by the policy

### PEN-41-AC5: audit written in the same transaction

- **Given** a coupling started and ended by the same supervisor
- **When** the end action runs and the audit writer is forced to fail in a test
- **Then** the whole change rolls back and ended_on stays null; on success one `assets.coupling.started` and one `assets.coupling.ended` row exist with the pair, the dates and the actor, and a correction of started_on to 2026-03-09 with reason "entered from the wrong gate log" writes `assets.coupling.corrected` with old and new values

### PEN-41-AC6: concurrent starts for the same pair

- **Given** two supervisors on two sessions
- **When** both start a coupling between T-114 and TR-208 for overlapping dates at the same instant
- **Then** exactly one row exists, the other request answers 409 `coupling_overlap`, and the database constraint, not only the service, is the arbiter

## Deferred

The refrigeration appliance record that PK7 couples to a vehicle belongs to the HVAC pack (AST-13, REF-04, Run 9 builds no pack content). The coupling link built here is the hook; no appliance data is created in this run.

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Owner (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
