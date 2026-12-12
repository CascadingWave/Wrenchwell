---
id: CO-R5-1
alias: "Run 5 CO-1 (file renamed: Run 4 already holds CO-1)"
title: "Run 5 platform seams: permission areas and verbs, numbering kinds, units, Parts menu group, bundle budget, isolation classes, lock file, catalog entries"
module: "Platform seams for Parts, inventory and purchasing (CO)"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Runs/Run5/work/stage3_registry.md (permission areas and verbs, naming and conventions, screen registry); Runs/Run5/work/grounding_A.md sections 2.1 to 2.7, 2.13, 2.17, 3 and findings 4, 8, 9, 14, 15, 17; grounding_C.md section 1c and lessons 17, 20, 21, 34; Addendum Run 5 D1, D3, D23, D24, D25, D26, D27, D28, D29"
parent: "Platform seams for round R1 (Addendum section 5). The row has no Module D text; this entry is the carrying requirement for the shared plumbing that INV-01, INV-08..INV-12, INV-06 and INV-07 and every later Run 5 round rely on. Carry-over entries CO-2 and CO-3 are in R4."
decisions: ["Addendum D1", "Addendum D3", "Addendum D23", "Addendum D24", "Addendum D25", "Addendum D26", "Addendum D27", "Addendum D28", "Addendum D29", "RS (roles, audit, retention, tenant isolation)"]
owner-overlap: "Every INV entry (areas, verbs, numbering, isolation), WOM-21/PMS-17/PLN-06/AST-20/WOM-62 re-opened entries (R2, R3), CO-2 (amended tests, R4), CO-3 (demo, docs, seed, R4), INV-33 (import kinds, R4)"
screens: ["nav (menu group Parts and its lazy routes)"]
components: ["Wrenchwell.Modules.Inventory and .Contracts", "Wrenchwell.Modules.Purchasing and .Contracts", "permission area constants and seed", "numbering kinds and units seed", "Parts menu group and lazy parent routes", "isolation test classes", "migration lock entries", "schema catalog entries"]
---

# CO-1 - Run 5 platform seams

## Requirement

Full source text: none (platform carrying requirement; no Module D row). Requirement statement: the shared plumbing Run 5 depends on exists, is registered in every place the platform expects, and is proven by structural and isolation tests, so that no later round adds a permission, a numbering kind, a unit, a menu item, a route, a table or an audit name in only some of the places.

Screens: the navigation shell only (menu group Parts; no new screen). Permission area: platform (no new user-facing permission beyond the two new areas below).

REUSE (confirmed paths, grounding_A): the four places an area lives: `backend/src/Wrenchwell.Modules.Access.Contracts/AccessContracts.cs:43-90` (`Areas` constants) and the `AreaActions.Own` map (about lines 96-118); `backend/src/Wrenchwell.Data/Seed/system-seed.json` (`permission_areas` lines 13-18, `area_actions` 21-30, `sensitive_actions` line 31); `backend/src/Wrenchwell.Modules.Tenancy/TenantProvisioning.cs` (`Definitions` about L22-62, `AllAreas()` about L75, `UpgradeAreas` L84, `UpgradeVerbs` L90-95), applied to existing organisations by `Hosting/TenantBaselineUpgrades.cs`; the verb CHECK `permission_action_check` last widened in M046:107-111 (27 verbs); numbering `numbering_sequence_applies_to_check` last re-added in M056:56-63, baseline rows in `Modules.Config/Seed/baseline-config.json` (numbering at about L281-289), `INumberingService.NextAsync` (`Config.Contracts`); the migration idiom and `[Migration]` class registration in `backend/src/Wrenchwell.Data/Migrations/Migrations.cs`, SQL in `Migrations/Sql/`, `MigrationSql.ForGroup`; the lock file `backend/tests/Wrenchwell.Tests.Structural/migrations.lock.json` with `MigrationLockTests`; `HandWritten/SchemaCatalogExtras.cs` and `AppDbContext.cs:138` hand-written model hook; the isolation suite `backend/tests/Wrenchwell.Tests.Integration/Isolation/` (G1 to G6, NC-1 to NC-7) and the per-round precedent `Run4/R8IsolationTests.cs`; CI selection `FullyQualifiedName~Isolation` in `scripts/ci/steps.txt` and `scripts/ci/check-negative-controls.sh`; `EndpointMetadataTests`; `ModuleReferenceTests`; `RuleGovernedLiteralTests`; `NoEgressAndNoLicenceTests`; the Projects module layout (`Wrenchwell.Modules.Work` Projects files, `Hosting/ProjectsRegistration`-style registration, `Api/Endpoints/ProjectEndpoints.cs`, `Api/Program.cs:55`); frontend `frontend/src/app/shell/menu.ts` (`MenuGroup`), `app.routes.ts` (lazy parent for projects, about L100), `shell/quick-find.ts`, `core/i18n.ts:11` label `parts`; the baseline `Storeroom` role in `TenancyContracts.cs:125`. NET-NEW: the two module pairs, the `inventory` and `purchasing` areas, six new verbs, five numbering kinds, the unit table seed, the Parts menu group and routes, the Run 5 structural and isolation test classes, migrations M059 onward.

### 1. Permission areas and verbs (in all four places plus the CHECK)

Areas and verbs are final (registry): inventory: view, create, edit, receive, issue, adjust, transfer, count, override, import, export, administer. purchasing: view, create, edit, approve, order, receive, import, export, administer. New verbs that widen `permission_action_check`: receive, issue, adjust, transfer, count, order (27 existing + 6 = 33). The other verbs (view, create, edit, approve, override, import, export, administer) already exist. The four places: (1) `Areas` constants and `AreaActions.Own` (these two areas are non-classic, so they list their own verbs); (2) `system-seed.json` `permission_areas`, `area_actions`, `sensitive_actions` (inventory.override, purchasing.approve, inventory.adjust); (3) `TenantProvisioning` `Definitions` baseline role grants and `AllAreas()`; (4) `UpgradeAreas` and `UpgradeVerbs` so existing organisations are back-filled when the Worker starts. Plus the CHECK re-added in a NEW migration (`DROP CONSTRAINT`, `ADD CONSTRAINT ... NOT VALID`, `VALIDATE`, under the same name, M059 per the Addendum).

Baselines (registry): Storeroom = inventory all except administer and override, purchasing view/create/edit/order/receive (amendment A7); Planner = inventory.view (work-order reserve through work_orders.edit); Technician = inventory.view, issue and return only through the work order parts panel gated by work_orders.execute; Supervisor = inventory.view/count/override plus inventory.edit (calibration approval, amendment A2), purchasing.view/approve; Auditor = view and export on both; Administrator = all. The Storeroom role description ("parts arrive in a later slice") is updated. Frontend keys `needs('inventory.view')` and `needs('purchasing.view')`; API gate `.Requires(Areas.X, Actions.Y)` on every endpoint.

### 2. Numbering kinds

Five new kinds: requisition (REQ-, 6 digits), purchase_order (PO-), receipt (RCV-), count_sheet (CNT-), transfer (TRF-); each `restart_rule never`, scope organisation, human ids like REQ-000001. `numbering_sequence_applies_to_check` is re-added in the new migration with the M056 list (`asset_short_code, import_batch, work_order, work_request, pm_schedule, inspection_instance, automation_rule, project`) plus the five; the baseline JSON gets the five rows; the baseline upgrade creates the sequence rows for existing organisations (grounding_A 2.13 requires a test that an existing org gets them). If INV-08 chooses numbering for part and bin short codes, those kinds are added here in the same CHECK.

### 3. Units and exact decimals

`unit_of_measure` seeded per organisation (existing organisations back-filled): each, box, case, pair, lb, kg, oz, gal, L, ft, m, hr, each with a scale (decimal places). Quantities `numeric(18,4)`, conversion factors `numeric(18,6)`, money `numeric(14,4)` unit cost and cents for line cost, all arithmetic in `decimal`; the rounding rule (half away from zero at the unit's scale) and `inventory.allow_negative_stock` (false) are rule data, not code literals. Test: 0.1 x 10 = 1 exactly. The existing meter unit list (`config_list` kind `unit_of_measure`, owned by meters) is untouched.

### 4. Parts menu group and lazy routes

`MenuGroup.id` is a closed union: add `parts` deliberately. Group "Parts" (never "inventory" as a label) holds Parts, Storerooms, Stock, Counts, Vendors, Requisitions, Purchase orders, Receiving, Parts to review; in R1 only Parts, Storerooms and Stock are routed and shown, later rounds add theirs (no dead links; an item appears only if the user holds the permission, so the menu never offers an item whose API answers 403). Routes: ONE lazy parent per top-level, `parts` (`loadChildren` to `parts.routes`) now and `purchasing` when R3 starts, each with `needs(...)`, literal segments before `:id`, `withLeaveGuard` on children, plus the scan top route `/p/:code` lazy. Strings for the new features live in lazy feature files, not in eager `core/strings`. Quick-find entries for the new screens.

### 5. Bundle budget

The initial bundle stays under 600 kB (never raised; Run 4 ended at 597.12). Every new route and string is lazy under the parent routes; the build gate checks it; the measured size is recorded in each round's status line.

### 6. Isolation classes

Every new table: composite PK (org_id, id) UUIDv7, FORCE RLS and `ww_tenant_isolation`, grants SELECT, INSERT, UPDATE only (ledger and price history SELECT and INSERT only), `tg_reject_delete`, `tg_reject_truncate`, `tg_bump_row_version` where mutable, `tg_immutable_keys`, entry in `SchemaCatalogExtras`. Per migration an isolation test class whose NAME CONTAINS "Isolation" (CI selects `FullyQualifiedName~Isolation`), copying `Run4/R8IsolationTests.cs`: A cannot read, insert or update B's rows, DELETE refused, org_id leads every key, each check paired with an owner-context negative control; test method prefixes NC1 and NC2 so `check-negative-controls.sh NC1 NC2` counts them. A cross-tenant guess of a part, storeroom, bin, vendor, PO or code answers 404 with the same body as a missing record.

### 7. Lock file and catalog entries

Each new SQL file hash goes into `migrations.lock.json` in the same change; M001 to M058 stay frozen (a CHECK widening or FK on an existing table goes in a NEW migration). Each table gets a `SchemaCatalogExtras` entry, a hand-written entity class under `HandWritten/`, a `Configure(modelBuilder)` call from `AppDbContext`, a data dictionary entry (regenerated from `tools/`, never hand-edited `Generated/`), audit event constants and entity-type constants in one class per module, entries in the event catalog doc, and retention record types registered with an explicit purge-supported flag (D25: stock_transaction, part, part_price, vendor, requisition, purchase_order, po_receipt, count_sheet and calibration_record not purged; stock_reservation purge-supported after 400 days once Fulfilled or Released; no user DELETE anywhere).

### 8. Module scaffolding and audit registry

`Wrenchwell.Modules.Inventory` + `.Contracts` and `Wrenchwell.Modules.Purchasing` + `.Contracts` under `backend/src/` with solution entries, DI in `InventoryRegistration.cs` and `PurchasingRegistration.cs`, endpoint files mapped from `Program.cs`; Purchasing carries only its contracts, constants and registration in R1. Boundary: Purchasing references Inventory.Contracts only; Work, Scheduling and Assets reference Inventory.Contracts only (`ModuleReferenceTests` holds). Audit names are three segments `module.entity.transition` in one constants class per module (the registry list of events, including `inventory.stock.received/issued/returned/scrapped/adjusted/opened/reversed/override`), with a registry structural test: unique names, three segments, every verb present in all four places (Run 3 had 23 mismatches). Actor mapping to `audit.audit_event` (human to user, system to system_job, rule to rule, import to system_job with the batch id; sync reserved) so that the audit CHECK is not widened [U, listed for Owner].

### 9. Idempotency, egress, licences

Every stock-changing and receiving endpoint takes `X-Client-Operation-Id` (existing idempotency table); the Worker host holds a per-organisation advisory lock and writes a heartbeat for new jobs (`StockConsistencyJob` in R1); no outside calls from jobs or workers, no vendor email, no PDF library, no new package licence (`NoEgressAndNoLicenceTests` holds). Online only; no offline sync; no push; email and in-app only to users.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. The only storeroom and purchasing persona is Gwendolyn Hebert (AI), so every storeroom default is "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: the Storeroom role must be able to do the job from day one and the Technician must issue only through the work order; the baseline split in the registry follows that [V registry, persona].
- Walter Fontaine [SME]: separation of duties (requester, approver, receiver) is carried by purchasing.approve and inventory.override being sensitive actions, not by a UI convention [V Addendum D16, D23].
- Lessons applied [V grounding_C]: permission areas in all four places (lesson 17, run 3 had 23 mismatches); isolation classes with "Isolation" in the name and negative controls (finding 17); initial bundle 600 kB never raised (lesson 20); existing-test edits disclosed per round (lesson 21); migration hygiene, no edits to applied files (lesson 34); menu offered but API refuses (D2, D3 walk defects of Run 4).
- Spec-accuracy [V grounding_A]: the Storeroom role currently holds only view grants and no parts area (finding 8); the Parts group is a label only and `menu.ts` has no Parts group (finding 14); `docs/data-dictionary`, `docs/audit/event-catalog.md` and the requirements README counts are stale (finding 15) and are regenerated from disk in R4 (CO-3).
- Tests that fail by design are amended with a register entry, not silently: Run3RoundR5aTests.cs:118 and :187-191, Run4RoundR4Tests.cs:182-193 and 317-320, Run3 R5aQa, R6aQa:55, Run4 PmPartsAndImportTests. None of these breaks in R1 (the M039 text is read, not the new columns; the copy and the PM adapter change in R2 and R3), so the amendments are listed here and executed in R2 and R4 (CO-2) [INF].
- Accessibility work: none (rescinded 2026-11-04); existing skip link and contrast tests stay [V registry].
- Audit actor mapping and the retention timing of record types (Addendum plans M065 for retention record types) are [INF]; lean register each table's record type in the round that creates it.

## Acceptance

### CO-1-AC1: Areas and verbs in all four places

- **Given** the Run 5 build
- **When** a structural test reads `AccessContracts.cs` (`Areas`, `AreaActions.Own`), `system-seed.json` (`permission_areas`, `area_actions`, `sensitive_actions`), `TenantProvisioning` (`Definitions`, `AllAreas`, `UpgradeAreas`, `UpgradeVerbs`) and the migration CHECK
- **Then** inventory has the 12 verbs and purchasing the 9 listed above in every place, the six new verbs are in the CHECK (33 total) and in `Actions` constants, inventory.override, purchasing.approve and inventory.adjust are sensitive, and any mismatch fails the test with the name of the place

### CO-1-AC2: Baseline roles and back-fill for existing organisations

- **Given** an organisation created before Run 5 and a new one
- **When** the Worker starts the baseline upgrade
- **Then** both hold the same baselines (Storeroom, Planner, Technician, Supervisor, Auditor, Administrator as in the registry), the existing organisation gains the areas without losing custom grants, running the upgrade twice changes nothing, and the Storeroom description no longer says parts arrive later

### CO-1-AC3: Every endpoint is gated (negative)

- **Given** all Run 5 endpoints
- **When** `EndpointMetadataTests` runs and a request is made with a user lacking the verb
- **Then** every endpoint has `.Requires(Areas.X, Actions.Y)` or `.Public`, a request without the verb answers 403, a request outside the caller's sites answers 404, and a Technician receives no 403 from an item the menu offers

### CO-1-AC4: Numbering kinds exist for new and existing organisations

- **Given** a new organisation and an existing one
- **When** the five kinds are requested through `INumberingService.NextAsync`
- **Then** the CHECK accepts them, the baseline row exists in both, the first ids are REQ-000001, PO-000001, RCV-000001, CNT-000001, TRF-000001, two parallel requests never return the same number, and a sixth unknown kind is refused

### CO-1-AC5: Units and exact decimals

- **Given** the unit seed and `decimal` arithmetic
- **When** the unit tests run 0.1 x 10, a case-of-12 conversion and the rounding rule, and a structural test scans the Inventory module and its SQL
- **Then** the result is exactly 1.0000, each organisation (new and existing) has the twelve baseline units with scales, the rounding mode and `inventory.allow_negative_stock` are rule data (`RuleGovernedLiteralTests` holds), and no double, float or real is used for a quantity, factor or unit cost

### CO-1-AC6: Parts menu group with lazy routes under one parent

- **Given** users with different grants
- **When** they open the shell and the routes `/parts/...` and `/p/:code`
- **Then** the Parts group shows only items the user can use (Parts, Storerooms, Stock in R1), the label is "Parts" and never "inventory", the routes load lazily under ONE `parts` parent with the permission guard and the leave guard, `MenuGroup.id` includes `parts`, a menu spec (`menu-run5-*.spec.ts`) asserts items per role, and existing accessible names are unchanged

### CO-1-AC7: Bundle budget holds

- **Given** the production build
- **When** the budget check runs
- **Then** the initial bundle is at most 600 kB (the budget is not raised), every Run 5 route and string chunk is lazy, and the measured size is recorded in the round status

### CO-1-AC8: Isolation classes with negative controls

- **Given** each migration of the round
- **When** the isolation job (`FullyQualifiedName~Isolation`) runs, then `check-negative-controls.sh NC1 NC2`
- **Then** a class with "Isolation" in its name exists per migration, A cannot read, insert or update B's rows, DELETE is refused, the ledger and price tables refuse UPDATE too, every positive check has an owner-context negative control with the NC prefixes, a table missing from `SchemaCatalogExtras` fails G1 and NC-4, and a copy of a Run 5 table without RLS is detected as leaking (the detector is not blind)

### CO-1-AC9: Cross-tenant guess answers 404

- **Given** ids and codes of another organisation (part, storeroom, bin, vendor, PO, short code)
- **When** each is requested
- **Then** every answer is 404 with the same body as a missing record

### CO-1-AC10: Lock file and migrations

- **Given** the new SQL files M059 onward
- **When** `MigrationLockTests` runs
- **Then** every new file has its SHA-256 in `migrations.lock.json`, M001 to M058 hashes are unchanged, each migration has a `[Migration]` class with the timestamp convention, and an unlisted migration fails the test

### CO-1-AC11: Catalog, dictionary and registry entries

- **Given** the new tables and events
- **When** the structural tests run
- **Then** every table is in `SchemaCatalogExtras` with its migration number, entity and flags, has a data dictionary entry and a hand-written entity, audit names are unique and three segments with a registered entity type, retention record types carry an explicit purge-supported flag, and no table grants DELETE

### CO-1-AC12: Module boundaries and egress

- **Given** the new projects
- **When** `ModuleReferenceTests` and `NoEgressAndNoLicenceTests` run
- **Then** Purchasing references Inventory.Contracts only, Work, Scheduling and Assets reference Inventory.Contracts only, contracts reference only SharedKernel and other contracts, no outbound call or new package licence is introduced, and no PDF library or vendor email path exists

### CO-1-AC13: Audit actor mapping

- **Given** ledger actor kinds human, import, rule, system and sync
- **When** audit entries are written
- **Then** they use the existing `audit.audit_event` actor values per the mapping, the audit CHECK is not widened, and the registry test fails if a Run 5 writer uses a value the CHECK refuses

### CO-1-AC14: Idempotency and worker lock

- **Given** a stock-changing endpoint and the `StockConsistencyJob`
- **When** a request is retried with the same `X-Client-Operation-Id`, and two job instances start for one organisation
- **Then** the first result is returned once, and only one job instance holds the advisory lock while the other skips and writes no duplicate heartbeat

### CO-1-AC15: Existing-test edits are disclosed

- **Given** the round status
- **When** a Run 5 change edits an existing test
- **Then** the status file lists it with the reason, none of the by-design failing tests above is silently weakened, and the amendments are recorded in the Run 5 decision register

## Out of scope here

The domain behaviour of each entry (parts, stock, labels, bill of materials, criticality: their own entries); purchasing endpoints and screens (R3); carry-over fixes and the amended tests execution (CO-2, R4); demo, docs, form-key re-base, seed with a Storeroom user and vendors (CO-3, R4); automation event `stock.low` (deferred, D30); external email, PDF generation, offline sync, accessibility work.

## Open questions

- Audit actor mapping for import and sync without widening the audit CHECK: lean as stated; confirm at Gate 5.
- Whether part and bin short codes use new numbering kinds: decided in INV-08.
- Timing of retention record-type registration versus M065: lean per round.

## Test notes

unit: units and rounding, numbering format. structural (`Run5RoundR1Tests.cs`): four-places permission registry, CHECK contents, numbering CHECK and baseline rows, menu union, lazy routes under one parent, no double or float in Inventory, event-name registry, catalog entries, lock file, module references, endpoint metadata, rule-governed literals. integration (`backend/tests/Wrenchwell.Tests.Integration/Run5/`): baseline upgrade for an existing organisation, numbering uniqueness under parallel calls, 403 and 404 cases. isolation: per-migration classes with "Isolation" in the name, NC1 and NC2 controls. frontend vitest: `menu-run5-*.spec.ts` per role. build: bundle budget gate. E2E `run5-r1.spec.ts`: Storeroom and Technician menus and route access (desktop) and a `@phone` navigation check at 320 px.

## Closure

Resolved in Run 5 (R1-R4): areas inventory and purchasing in all four places plus the verb CHECK, numbering kinds (incl. calibration_record), units and exact decimals, the Parts menu group with every item (Parts, Storerooms, Stock, Reorder, Parts to review, Counts, Calibration, Vendors, Requisitions, Purchase orders, Receiving), isolation classes for every Run 5 table, permission backfill for existing organizations, and the form-key re-base 246 -> 305 (K246).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
