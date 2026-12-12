---
id: PEN-06
title: "Calculation registry"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-06; Module K PEN-06; CG-04; F5 CG5; REF-18 to 20, 23, 26"
tag: PARTIAL
decisions: ["PK1", "D1", "D2", "D3", "D9", "D28", "D29", "D30", "D31", "Addendum premise 4"]
owner-overlap: "PEN-07 events and calculated steps, PEN-08 decimals, PEN-09 recompute, PEN-17 effective-dated attributes (R2), PLT-55 to 61 rules and automation (no path), PLT-58, DI4, KPI definitions (pattern copied, not shared)"
screens: ["scr-calc-list (new, existing list pattern)", "scr-calc-parameter-set-form (new, existing form pattern)", "scr-calc-run-detail (new, existing detail pattern)"]
components: []
---

# PEN-06 - Calculation registry

## Requirement

Full source text: "**Calculation registry.** The core has a **registered, versioned calculation** extension point. Each calculation has a name, version, source citation, effective dates, an input list and a result list. It runs as core code with pack parameters (rates, thresholds, windows). Every run **stores its inputs, result and calculation version**. A stored result is never edited; a correction is a new run by addendum. Rules (PLT-55 to 61) and AI cannot call, change or run a calculation. **Acceptance:** re-running a stored run with its stored inputs gives the same result; the AI and rule interfaces have no path to it"

Open question carried from the source: PK1. Decided: yes, the core ships calculation code that packs only parameterize; no customer-written or AI-written calculation.

## Grounding

- Tag: PARTIAL. REUSE: the as-of rule store (`rules.rule_set` and `rule_value`, `Data/RuleLookup.cs:17`), the registry precedent `app.kpi_definition`, `kpi_definition_version` and `kpi_snapshot` with DI-keyed `IKpiCalculator` (`M069_ReportingCore.sql:58,120,321`; `KpiCalculators.cs:83`; `ReportingRegistration.cs:25-29`), exact decimals (PEN-08), the separate-approver helper, the table recipe. NET-NEW: the registry, parameter sets, the stored run, supersession by addendum, the no-path structural test.
- `IReadingCalculationExtension` with `Calculate(readings, rules)` returning one decimal exists in `Wrenchwell.Packs.Contracts/PackContracts.cs:35-41`, registered through `RulesService.cs:344-349` `PackRegistry.All<T>()`; no consumer exists (grep `All<I`, `IReadingCalculation` finds only definitions).
- Module boundary test: a module references only SharedKernel, Data, Packs.Contracts and Contracts projects (`ModuleReferenceTests.cs:7-12`); the Automation boundary test `Run4RoundR7Tests.cs:239-247` forbids non-Contracts references only, so a Calculations Contracts project would stay reachable.
- The automation action catalogue is closed (notify, assign, set_field, create_work_order; `AutomationModel.cs:107-110`); the AI actor kind exists (`SharedKernel/Core.cs:60`) with one enforcement point (`PmScheduleSupport.cs:761`).
- Numeric stores: `rule_value.value_number numeric(24,8)` (M006:247); `meter_reading.value numeric(20,6)` (M009:117).
- SAF-K1-14: `IReadingCalculationExtension` returns one decimal from readings; the K text needs an input list, a result list, a version and a citation. Resolution: the unused interface is removed from `Packs.Contracts` (it would let a pack ship calculation code, which D2 and PK1 forbid) and replaced by `ICalculation` in the new Calculations Contracts project; a structural test asserts `Packs.Contracts` exposes no calculation interface.
- SAF-K1-15: "rules and AI cannot call a calculation" is structurally true by the closed action list but untested for calculations. Resolution: the no-path tests of AC5 (RS).
- SAF-K1-16: module boundary rule. Resolution: new module pair `Wrenchwell.Modules.Calculations` and `Wrenchwell.Modules.Calculations.Contracts`; consumers (Work for calculated steps, Scheduling and Work for events) reference only the Contracts project.

## Design

Rulings applied: D1 (registry data is tenant tables, filled by pack seed content when a pack is switched on; tests use the fixture pack `test_pack`), D2 (calculations are core code registered by name and version; packs supply parameter sets; every run is stored append-only; no customer-written or AI-written calculation), D3 (decimals as strings with a declared scale in JSON; no float or double in the module).

Code registry:
- `ICalculation` in `Wrenchwell.Modules.Calculations.Contracts`: `Name`, `Version` (integer), `Descriptor` (citation text, input spec: name, type `decimal|integer|date|text`, unit, scale; result spec; parameter spec; declared emitted events: event name, result name, comparison `gt|ge|lt|le`, parameter holding the limit; `SeriesScope` none or series, PEN-09), and a pure `Calculate(inputs, parameters)`. `CalculationRegistry` resolves `(name, version)` from DI; a duplicate `(name, version)` stops startup. A released version is never removed or changed (golden vector files per version, AC1). Implementations live only in the Calculations assembly; `PackRegistry` never loads an `ICalculation` from a pack extension assembly.
- Core ships two pack-neutral calculations in R1 (no pack content, no regulatory claim): `ratio_annualized` v1 (`quantity_added`, `charge`, `period_start`, `period_end` give `rate_percent` = added / charge x 365 / days x 100) and `difference_from_reference` v1 (`reading`, `reference` give `difference` and `within_tolerance`). `running_total` v1 (series scope, PEN-09) ships in the same module.

Data (new migration for the calculation tables; number assigned at build):
- `app.calc_parameter_set` (org_id, id, code, calculation_name, calculation_version, set_version, parameters jsonb validated against the calculation's parameter spec, rounding (`mode half_away_from_zero|half_even`, `scale`) inside the parameters, citation NOT NULL, effective_from date NOT NULL, effective_to date NULL, status `draft|approved|superseded|withdrawn`, pack_code NULL, supersedes_id, approved_by, approved_at). A trigger keeps approved sets of one code from overlapping in time (WW001) and freezes approved, superseded and withdrawn rows (WW003). Pack seed content arrives as `draft`; approval needs a different person (`IApprovalPolicy.EnsureSeparateApprover`, rule data is regulated content).
- `app.calc_run` (org_id, id, site_id NULL, calculation_name, calculation_version, parameter_set_id, inputs jsonb, results jsonb, as_of_date date, occurred_at timestamptz, actor_kind, subject_kind NULL, subject_id NULL, series_key NULL, input_hash, result_hash (sha256 of canonical JSON), chain_depth smallint, supersedes_run_id NULL, correction_reason NULL, created_at, created_by). Append-only: `ww_app` has SELECT and INSERT only, a `tg_a_calc_run_frozen` trigger rejects UPDATE and DELETE (M046 items 3 and 9). A CHECK built on `jsonb_path_exists` refuses any JSON number in `inputs` and `results` (decimals are strings with a declared scale). Unique index on `(org_id, supersedes_run_id)` where not null, so a run is corrected at most once.
- Rule data: `calculations.engine` rule set (`event_chain_max_depth` default 3).

Service and API (permission area `calculations`, existing verbs, no CHECK widening; new area added in the five places of the conventions digest section 5, grants: Technician view and create, Supervisor view, create, Auditor view, Administrator all):
- `GET /calculations` (registered calculations and versions, `calculations.view`); `GET|POST /calculations/parameter-sets` (`calculations.view`, `calculations.edit`); `POST /calculations/parameter-sets/{id}/approve` (`calculations.approve`, other person); `POST .../withdraw` (`calculations.edit`).
- `POST /calculations/runs` (`calculations.create`, header `X-Client-Operation-Id` required, idempotent); `POST /calculations/runs/{id}/supersede` with a reason (`calculations.create`); `GET /calculations/runs` and `/{id}` (`calculations.view`); `POST /calculations/runs/{id}/replay` (`calculations.view`, stores no run, returns match true or false).
- The runner takes the parameter set in force on the as-of date (local date of `occurred_at` in the site zone), refuses actor kinds `ai`, `rule`, service account and import with 403 `calculation_actor_not_allowed`, and writes the run and its audit rows in one transaction.

Audit events and retention: `calculations.parameterset.drafted`, `.approved`, `.withdrawn`, `.superseded`; `calculations.run.completed`, `calculations.run.superseded`, `calculations.run.replayed`, `calculations.run.refused`. Record types in system-seed: `calc_parameter_set` (event superseded, regulated true) and `calc_run` (event created, regulated true, purge false). RS: roles, audit, retention, identity (actor kinds).

Protected attributes: calculation code and version, parameter sets and every stored run; AI and rules cannot create, change or run any of them (D2, D30).

Thin screens (lazy route `admin/calculations`, `needs('calculations.view')`): `scr-calc-list`, `scr-calc-parameter-set-form`, `scr-calc-run-detail` (inputs, results, version, parameter set, supersedes chain, Replay button).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Colette Landry [SME]: an annualized leak rate is arithmetic a practitioner will recompute on a calculator; store the inputs and the formula version so the number can be checked, and keep the rate limit as pack data, not code.
- Imani Broussard [SME]: any path from an AI feature to a stored regulated number is a finding; the test must prove the absence of a path, not rely on convention.

## Acceptance

### PEN-06-AC1: Re-running a stored run gives the same result (source acceptance)

- **Given** parameter set `test_pack.leak.default` (limit "20.00", rounding half_away_from_zero scale 2, citation "fixture", effective 2027-01-01) approved, and a run of `ratio_annualized` v1 with `quantity_added` "6.000", `charge` "120.000", `period_start` 2027-01-01, `period_end` 2027-03-15 (73 days)
- **When** the run is stored, then replayed with its stored inputs, parameter set and version, and the golden vector file for v1 is evaluated
- **Then** `rate_percent` is "25.00" in the run and in the replay (`match: true`, equal result hash), the replay stores no run, and the golden vectors for v1 still pass after a v2 of the calculation is released (the old version stays callable)

### PEN-06-AC2: A stored result is never edited; correction is a new run by addendum

- **Given** the run of AC1
- **When** a user tries an UPDATE or DELETE (as `ww_app`), and then supersedes it with corrected `charge` "125.000" and reason "Charge corrected from nameplate"
- **Then** the UPDATE and DELETE are refused by the database (no grant, frozen trigger), the new run stores `rate_percent` "24.00" with `supersedes_run_id` set, the old run is unchanged, a second supersede of the old run is refused 409 `calc_run_already_superseded`, and `calculations.run.superseded` is audited

### PEN-06-AC3: Decimals are strings with a declared scale (negative)

- **Given** a run request whose `charge` is the JSON number 120.5 instead of the string "120.500", or "120.5000" at scale 3
- **When** it is posted
- **Then** it is refused 422 "Send quantities as text with 3 decimals" and nothing is stored; a direct insert of a JSON number into `inputs` is refused by the CHECK

### PEN-06-AC4: Parameter set by as-of date, two-person approval

- **Given** a pack seed that loaded parameter set `test_pack.leak.default` v2 (limit "15.00", effective 2027-03-15) as draft by administrator A
- **When** A tries to approve it, then administrator B approves it, and a run occurring 2027-03-12 and a run occurring 2027-03-15 are stored
- **Then** A is refused 403 ("You drafted this set; another administrator must approve it"), B's approval supersedes nothing that overlaps and audits `calculations.parameterset.approved`, the first run uses v1 and the second uses v2, and an approved set overlapping an existing approved set of the same code is refused 409 `calc_parameter_overlap`

### PEN-06-AC5: No path from Automation, rules or AI (structural, RS)

- **Given** the compiled solution and a test-only fixture project named `Wrenchwell.Modules.Automation.Fixture` that references the Calculations module
- **When** the structural tests run: (1) the transitive project-reference closure of the Automation, Rules and any project with Ai in its name contains neither `Wrenchwell.Modules.Calculations` nor its Contracts; (2) no type of those assemblies refers to a Calculations type; (3) the automation action catalogue contains no calculation kind; (4) every `/calculations` route has `.Requires(Areas.Calculations, ...)`; (5) `Packs.Contracts` exposes no calculation interface and `PackRegistry.All<ICalculation>()` is empty; (6) all `ICalculation` implementations are in the Calculations assembly
- **Then** all pass on the real tree and test (1) fails on the fixture project (detector control); and an integration call to `POST /calculations/runs` with an `ai` actor, a rule actor and a service account each answers 403 `calculation_actor_not_allowed` and stores nothing

### PEN-06-AC6: Tenant and site isolation with negative controls

- **Given** a run and a parameter set of organization A (site "South" for the run), and an out-of-site user of A
- **When** a user of organization B and the out-of-site user read, replay or supersede the run, and A's own site user reads it (negative control NC1_), and the owner insert path is not refused by the policy (NC2_)
- **Then** both strangers get 404 `not_found` with no row in lists or counts; the owner reads and replays; the isolation class `Run9 Calculations Isolation` covers `calc_parameter_set` and `calc_run` with FORCE RLS, composite key, UUIDv7 check and no DELETE grant

### PEN-06-AC7: Audit written in the same transaction

- **Given** a run is stored
- **When** the transaction commits
- **Then** `calculations.run.completed` is in the same transaction with calculation, version, parameter set and result hash; with a forced audit failure no run row exists

### PEN-06-AC8: Idempotent run and concurrent supersede

- **Given** the same run request sent twice with the same `X-Client-Operation-Id`, and two users superseding the same run at once
- **When** all commit
- **Then** exactly one run exists for the operation id (the second returns the first), and exactly one supersession exists (the loser gets 409 `calc_run_already_superseded`)

### PEN-06-AC9: Duplicate registration and unknown calculation (negative)

- **Given** a test host registering `ratio_annualized` v1 twice, and a run request naming `no_such_calc`
- **When** the host starts and the request is posted
- **Then** startup stops with a message naming the duplicate; the request is refused 422 "Unknown calculation" and nothing is stored

## Deferred

Pack-specific calculations beyond the three pack-neutral ones (for example a refrigerant leak-rate set for a regulation) are added as reviewed core code with a parameter set when the pack is built; no pack content ships in this run (D30).

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
- This entry: Screens scr-calc-list, scr-calc-parameter-set-form, scr-calc-run-detail built in 8eceb1d.
