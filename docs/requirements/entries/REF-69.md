---
id: REF-69
title: "Importing history: staged, counted only after a person accepts it"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-69; grounding G5 (REF-69); Run 14 Addendum RR26, RR2, RR11"
tag: PARTIAL
decisions: ["RR26", "RR2", "RR11", "RR7", "PLT-22", "RF12"]
owner-overlap: "PLT-31/PMS-18 (import service), REF-23/24 (calculation and restatement, R3), REF-09 (transaction record, R1/R2), REF-68 (pending items), REF-73 (permission accept_history), REF-70 (person-only)"
screens: ["Imports (existing, template refrigerant_history)", "Imported history (lazy route refrigerant/imports)"]
components: ["RefrigerantImportTemplate (IImportTemplate)", "app.imported_history_row (M280)", "ImportedHistoryService", "IAcceptedImportedAdditions", "CalcRecomputeWorker (reused)"]
---

# REF-69 - Importing history: staged, counted only after a person accepts it

## Requirement

Appliances and past additions import through the export service with a dry run (PLT-31, PMS-18). Imported rows carry the batch ID and actor type, are marked imported and unsigned (PLT-22), and count toward a leak-rate calculation only after an approver accepts them for that purpose, because a missing or wrong old entry changes the current answer. The first rolling-average calculation after Jan 1, 2026 may use imported additions from that date. An imported 2026 addition is listed as "not yet accepted for calculation"; after approval the later rates are restated (REF-24).

Priority (F5 file): Should (Pack-1). Source (F5 file): PLT-31; PLT-22; WOM-44; S84 84.106(b)(2); SME:CL, WF. Open question: none (R7-Q1 to Q4 added in the spec).

## Grounding

Tag: PARTIAL. Dry run, batch id and recompute are reused; the staging table, the person-only acceptance and the restatement trigger are new.

- `Modules.Imports/ImportService.cs` dry run and commit share one apply path (`:183-250`; the dry run rolls back, `:332`); batch id stamped (`AssetService.cs:175 ImportBatchId`); undo by compensating row (`StockLevelImport.cs:168-174`); actor source `import_batch` during apply (`ImportService.cs:290-291,409-410`); template registry `IImportTemplate` (asset, location, meter reading `MeterImportTemplates.cs:92`, stock levels).
- F5-REF-69-1 (blocker class): any regulated pack write under `import_batch` is refused 403 (`SharedKernel/RegulatedActorGuard.cs:23`). Imported rows therefore cannot be pack records or R2 transactions; they land in a distinct staging table. RR26 fixes the name `imported_history_row` (G5 floated `imported_history_acceptance`; state lives on the row).
- F5-REF-69-3: acceptance must restate: Run 9 recompute handles attribute corrections (`Hosting/AttributeRecomputeJob.cs:16-34`) and series late runs (`CalcRecomputeWorker`, `CalculationServices.cs:826-845`); acceptance enqueues the same request type for series `appliance:<asset_id>` (R2 key builder). Supersession never edits (`:405-408`).
- F5-REF-69-4: KPI exclusion for imported rows (PLT-22) was not found for refrigerant tables; stated here as a requirement of the staging table and the report sources.
- F5-REF-69-5: the SME "compare pounds by appliance with the previous import" is part of the dry run result.
- RR11: an exceedance found only by the restatement is NOT auto-created; it becomes a review task and a data-quality item.

## Design

- Table `app.imported_history_row` as in the spec section 2.1 (composite PK (org_id,id), FORCE RLS, no DELETE, decision columns only updatable, final after decision). Migration M280.
- Template `refrigerant_history` (code constant in content): columns appliance code, date, pounds, ounces, refrigerant type, reason, cylinder text, note. Dry run reports row errors (unknown appliance, retired appliance, unknown type or reason code, duplicate `row_hash`, future date) and warnings (before install date, above full charge), and the pounds-by-appliance block for this file and the previous batch. Commit stages rows `pending` in one transaction and writes `refrigerant.import.committed` (counts). It creates no transaction, clock, exceedance or notification.
- Accept and reject: row, selection or batch (`expectedPendingCount` guards a concurrent decision), person-only (`refrigerant.accept_history` at the appliance site); sources import, rule, sync, ai, system and API keys are refused with `records.regulatedaction.refused` (RR2, RR26). One transaction: state update `WHERE state='pending'` (affected rows must equal the expected count), audit `refrigerant.import.accepted|rejected`, recompute request for each affected appliance series. Reject requires a reason. Decisions are final.
- Calculation boundary: `IAcceptedImportedAdditions.ForSeriesAsync(applianceId)` returns accepted rows only; the R2 input provider unions them with posted transactions by occurred date, flagging `imported: true` in the stored inputs so a result shows which inputs were imported. Pending and rejected rows are invisible to every calculation (test).
- Dates: `occurred_on` is the site-local date; the calculation orders by (occurred time, created, id). Rolling windows use stored site-local dates (RR7). `imported_at` and `decided_at` come from the DB clock.
- Time before the first rolling window: rows older than the configured start are staged and listed but the calculation ignores them by its own window rule; nothing is silently dropped.
- Retention: rows follow the refrigerant transaction record type retention; never deleted. RS: isolation, person-only, no float.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME:CL, INF]: a missing or wrong old addition changes the current answer, so nothing imported should count until someone has looked at it.
- Data engineer [SME, INF]: an engineer deletes a mistaken line in a spreadsheet before import; show the sum of pounds by appliance against the previous import so a missing line is visible. KPIs stay free of imported rows.
- Compliance manager [SME:WF, INF, U]: one person importing and accepting their own file defeats the purpose; ask Owner whether that needs a second person (R7-Q1).

## Acceptance

### REF-69-AC1: imported 2026 addition is "not yet accepted", then restated after approval (source acceptance)
- **Given** appliance RTU-4 (full charge 120.000 lb, illustrative parameter set, limit 10) with a posted addition of 6.000 lb on 2026-09-02, and Dev Patel commits a file with an addition of 18.000 lb on 2026-03-10
- **When** the batch is listed, then Dev's colleague Sam Rivera (holder of `refrigerant.accept_history`) accepts the row with reason "Matches invoice 4471"
- **Then** before acceptance the row reads "not yet accepted for calculation" and the 2026-09-02 result is unchanged; after acceptance one recompute request is queued, the later rolling results are superseded by new results that include the 18.000 lb (old results stay visible as superseded) and `refrigerant.import.accepted` is written in the same transaction

### REF-69-AC2: dry run equals commit path and shows the comparison
- **Given** a file of 40 rows for 6 appliances, one row with an unknown appliance, one duplicate of an earlier import
- **When** Dev runs the dry run, then commits the corrected file
- **Then** the dry run lists the two errors with line numbers, shows pounds by appliance against the previous batch, writes nothing; the commit stages the valid rows `pending` and the duplicate is refused by `row_hash`; the dry run and commit results agree on counts

### REF-69-AC3: person-only, refused for non-person sources (negative)
- **Given** a pending row and an API key of the organization, a rule, a sync replay and an AI actor
- **When** each attempts `POST /refrigerant/imported-history/{id}/accept`
- **Then** each gets 403 `regulated_action_person_only`, each refusal writes `records.regulatedaction.refused` with its actor kind, the row stays `pending`, and no recompute is queued

### REF-69-AC4: permission and separation
- **Given** Maria Ortega (technician baseline: `refrigerant.view`, `refrigerant.create`) and Hannah Pruitt (planner)
- **When** each posts accept on a pending row
- **Then** both get 403 (missing `refrigerant.accept_history`); the same person who committed the file may accept when holding the verb (default, R7-Q1), and both ids appear in the audit row

### REF-69-AC5: concurrent accept and reject, and replay
- **Given** one pending row and two approvers
- **When** one sends accept and the other reject at the same time, and the accept is then replayed five times with the same `X-Client-Operation-Id`
- **Then** exactly one decision is stored (the loser gets 409 `import_row_decided`), one audit row and one recompute request exist, and the five replays return the first answer without a second recompute

### REF-69-AC6: restatement never creates an exceedance (RR11)
- **Given** an accepted row that, after restatement, makes a result for 2026-09-02 newly exceed
- **When** the recompute worker runs
- **Then** no exceedance record, clock or work order is created; a review task and a `exceedance_found_by_recompute` data-quality item appear for a person; the notification goes to the configured roles

### REF-69-AC7: isolation and KPI exclusion (negative control)
- **Given** Alpha rows at Plant 1, a Bravo administrator with every refrigerant verb in Bravo, and a Plant 2 only approver
- **When** each lists, accepts or compares the Alpha batch
- **Then** Bravo gets 404 (same body as unknown), the Plant 2 approver gets 404 for the Plant 1 row, KPI and totals in `ref.additions_by_period` exclude imported rows by default; NC1 (Plant 1 approver accepts, 200) and NC2 (Alpha admin lists, 200)

## Deferred

An "accepted in error" state (R7-Q2); importing appliances with their full charge (appliance import uses the existing asset template and the protected-attribute refusal: full charge is not importable, RR2); cylinder rows from files; EPA submission records.
