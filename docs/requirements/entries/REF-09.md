---
id: REF-09
title: "Refrigerant transaction record per appliance (exact decimal pounds)"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-09 (S84 84.106(l)(2); S82 82.157(l)(2); INV-31; INV-11; SME:CL); grounding G1 (REF-09) and G2 (REF-14, REF-11); Run 14 Addendum RR5, RR13, RR28"
tag: NET-NEW
decisions: ["RR5", "RR13", "RR28", "RR2", "FL9", "PEN-18"]
owner-overlap: "REF-10 (inline appliance), REF-11 (R2: contractor service columns), REF-12 (R2: reason codes), REF-14 (R2: reversal and correction service), REF-15 (R2: cylinder), REF-18 to REF-23 (R2 and R3: leak-rate runs read these rows in occurred-at order), REF-30 (R3 and R4: the exceedance date is the occurred-at of a row), REF-69 (R7: accepted imports call the same post service), REF-71 and REF-72 (R7: quick add and offline replay), REF-64 (R6: retention)"
screens: ["Post a transaction (refrigerant/post)", "Appliance (transactions table)", "Transaction detail (refrigerant/transactions/:id)"]
components: ["app.refrigerant_transaction (M226)", "RefrigerantTransactionService.PostAsync", "IRefrigerantTransactionPreInsert", "IRefrigerantTransactionObserver", "POST and GET /refrigerant/transactions", "GET /refrigerant/transactions/{id}", "tg_refrigerant_transaction_frozen, _check, _stamp", "InventoryBaseline (lb scale 4)", "RefrigerantEvents"]
---

# REF-09 - Refrigerant transaction record per appliance (exact decimal pounds)

## Requirement

**Refrigerant transaction record per appliance.** Types: add, recover (remove), disposal removal. Fields: appliance identity and location; date of the service (occurred-at, site-local date); part or parts serviced; type of service for each part; name of the person performing it; amount and type of refrigerant; the full charge in force; the leak rate and method (computed, REF-23; not applicable for disposal, post-retrofit, new installation or seasonal variance); source cylinder (REF-15); work order link; reason code (REF-12). Quantity is stored as an **exact decimal in pounds** (entry in pounds and ounces is converted exactly).

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(l)(2); S82 82.157(l)(2); INV-31; INV-11; SME:CL

Open question (F5 file): Is a decimal pound quantity supported by INV units of measure? (CG6)

Acceptance (F5 file): a transaction cannot be saved without an appliance, a date, a quantity, a refrigerant type and a person; 12 lb 8 oz is stored as 12.5 lb with no rounding error; the saved record shows every field of S84 84.106(l)(2)(i) to (viii).

DEVIATION (Addendum RR5, over G1's recommendation of a pack record `refrigerant_service`): the record is a PACK-OWN append-only table, not `stock_transaction` and not a pack record. R1 defines the table; R2 adds its service columns and the cylinder tables.

## Grounding

Tag: NET-NEW (PARTIAL in G1 before RR5).
- CG6 is closed: `app.unit_of_measure` seeds `lb` and `oz` (kind weight, scale 3, `Modules.Inventory/InventoryBaseline.cs:19-22`); scale 0 to 4 is allowed, can be raised never lowered (`InventoryAdmin.cs:61`, M059:101); conversion `StockMath.ToBase` is exact and refuses an inexact result (`StockLedger.cs:239-262`). One ounce is 0.0625 lb and needs scale 4: raise `lb` to 4 (spec 2.7).
- The stock ledger cannot carry the record (F5-REF-14-1): `stock_transaction` has no occurred-at (only `recorded_at DEFAULT now()`, M059:536), requires `part_id` and an active `bin_id` (M059:517-519), kinds are a closed CHECK, a reversal is a whole-row `adjust` (`StockService.cs:154-159`), and M059 is frozen. PEN-18 pack transaction types (M093) stay available for an optional cylinder stock link (R2).
- Pack record entries are human-only and hang on a pack record (M113:68-98); a transaction is not a pack record (RR5), so the occurrence block (M215) is not used: the table carries its own `occurred_at`, `recorded_at`, `late_entry`, `late_reason` with the M030:188 CHECK pattern (F5-REF-11-1).
- Append-only pattern: `app.calc_run` (M084:108-166) and `stock_transaction` (M059): `SELECT, INSERT` grants, `tg_reject_update_delete`, truncate guard, idempotency unique index (`uq_stock_transaction_idempotency`, M059:544).
- Late-entry margin pattern: `workorders.late_margin_minutes`; Fleet's `fleet.dvir.late_margin_minutes` pack setting; codes `occurrence_late_reason_required`, `occurrence_future_time` (`Retention/PackRecordR12Support.cs:372-373`).
- Idempotent create: `RequiresOperationId().ReplayCreatedAsOk()` (`PackRecordEndpoints.cs:25`, `Pipeline.cs:555-582`).
- Person-only: `RegulatedActorGuard.IsAllowed` (`SharedKernel/RegulatedActorGuard.cs:10-35`); refusal event `records.regulatedaction.refused`.

F5-REF-09-3: entries are human-only; a transaction created by import or sync cannot be a person's write: imports go through the staging table (R7). F5-REF-09-5: where the owner adds its own refrigerant there may be no stock part at all: a transaction never requires a ledger row or a cylinder. F5-REF-09-6: the S84 84.106(l)(2) field list is the column list; none of that text ships as prose.

## Design

- Table `app.refrigerant_transaction` (spec 2.2; M226): columns `direction` (`add`, `recover`, `disposal_removal`), `occurred_at`, `occurred_time_known`, `service_date`, `site_time_zone`, `recorded_at` (DB clock), `late_entry`, `late_reason`, `refrigerant_type`, `quantity_lb numeric(18,4)`, `entered_pounds`, `entered_ounces` with the CHECK `quantity_lb = pounds + ounces * 0.0625` in exact numeric arithmetic, `full_charge_lb` (NULL = unknown), `full_charge_history_id`, `appliance_snapshot` (tag, name, location path, parent tag, values in force on the service date), `parts_serviced` (`[{part, service}]` from two content lists), `performed_by_user_id` or `performed_by_name`, `work_order_id`, `reverses_id`, `corrects_id`, `source`, `actor_kind human`, `operation_key`; append-only (frozen trigger, no UPDATE or DELETE even for the owner), unique operation key, one reversal per row. R2 adds `reason_code`, `reason_text`, contractor columns and `cylinder_id` (additive, M232 onward).
- Routes (spec 4.2): `POST /refrigerant/transactions` (`refrigerant.create` at the appliance's site, person only, `RequiresOperationId().ReplayCreatedAsOk()`), `GET /refrigerant/transactions`, `GET /refrigerant/transactions/{id}`. Rules (spec 4.5): exact pounds and ounces (never rounded; 422 `quantity_not_exact`), every missing mandatory field listed in one 422 (appliance, date, quantity, refrigerant type, person), late and future handling, snapshot as of the service date, blank charge stored as NULL with warning `full_charge_unknown`, type mismatch as a warning, parts and service type from the pack lists, optional work order link. The DB stamp trigger sets `recorded_at` and `service_date`; a client value is ignored.
- Series order for the calculation (R2): `(occurred_at, created_at, id)` by the index `(org_id, appliance_asset_id, occurred_at, created_at, id)`; two technicians posting to one appliance both post (no field conflict); the leak-rate series key is `appliance:<asset id>` (R2).
- Seams R1 ships and R2 to R7 use: `IRefrigerantTransactionPreInsert`, `IRefrigerantTransactionObserver`, the single writer `PostAsync`.
- `lb` scale 4 (spec 2.7), audit `inventory.unit.scale_raised`.
- Audit: `refrigerant.transaction.posted`, `refrigerant.transaction.late_entry`; reused `records.regulatedaction.refused`, `refrigerant.appliance.inline_created` (REF-10). Retention: record type `refrigerant_transaction` in `system-seed.json`, `regulated: true`, `purge: false`, follows the asset; periods are REF-64 (R6). Table registration, schema catalog row, data dictionary.
- Content: lists `refrigerant_serviced_parts` and `refrigerant_service_types` (starter); settings `refrigerant.late_margin_minutes`, `refrigerant.future_tolerance_minutes`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: occurred-at and recorded-at on every transaction and the append-only log are what make a rate believable; two additions the same day for the same leak must both post [INF].
- Anil Raman [SME]: failure data needs the true time of the service, not the time someone typed it [INF].

## Acceptance

### REF-09-AC1: a transaction cannot be saved without appliance, date, quantity, type and person (source acceptance)
- **Given** Tomas Reyes (Technician baseline, `refrigerant.create` at Plant 1), the pack on, and appliance "RTU-4 circuit A"
- **When** he posts a body with no `applianceId` and no `newAppliance`, no quantity, no `refrigerantType`, and sends `performedByUserId` of a user who is inactive
- **Then** the answer is one 422 listing every problem (`applianceId`, `quantity`, `refrigerantType`, `performedByUserId`), no row exists, and posting again with all five fields valid is 201 with the saved record

### REF-09-AC2: 12 lb 8 oz is stored as 12.5 lb with no rounding error
- **Given** the appliance with full charge 100 lb in force on 2027-03-01 and Tomas
- **When** he posts `enteredPounds` 12 and `enteredOunces` 8 for an addition occurred 2027-03-01T15:00:00-06:00; then 1 oz alone; then 0.5 oz; then 16 oz; then `quantityPounds` 0.0001
- **Then** the first stores `quantity_lb` 12.5000 with entered pounds 12 and ounces 8 shown; the second stores 0.0625; the third is 422 `quantity_not_exact` (0.5 oz is 0.03125 lb, five places) with nothing written; the fourth is 422 (enter pounds); the fifth stores 0.0001; no value passes through a floating point type (the float scan covers the module and the entity)

### REF-09-AC3: the saved record shows every field of the source list
- **Given** the stored row of AC2 with parts `[{compressor, replace}]`, performer Tomas and a work order link
- **When** a reader calls `GET /refrigerant/transactions/{id}`
- **Then** the answer shows the appliance identity and location (snapshot: tag, name, location path, equipment), the service date and time and the site zone, the parts serviced and the service type of each, the performing person, the amount and the refrigerant type, the full charge in force (100) with the history row it came from, the work order link, and the fields owned by later rounds as "not recorded yet" (cylinder, reason code, leak rate and method); every value is a string, no floats

### REF-09-AC4: occurred-at versus recorded-at, the site date, late and future (negative)
- **Given** Plant 1 in America/Chicago, a late margin of 60 minutes and a future tolerance of 5 minutes
- **When** Tomas posts occurredAt 2027-03-01T03:30:00Z (client also sends a fake `recordedAt`), then occurredAt 20 days ago with no late reason, then with the reason "Paper log entered after the visit", then occurredAt 2 hours in the future
- **Then** the first stores `service_date` 2027-02-28 (the site-local date) and `recorded_at` from the DB clock, not the client value; the second is 422 `occurrence_late_reason_required`; the third stores `late_entry` true with the reason and writes `refrigerant.transaction.late_entry` as well as `.posted`; the fourth is 422 `occurrence_future_time`

### REF-09-AC5: append-only for every role; person only; permissions
- **Given** stored rows, an API key (service account), a rule, Omar Haddad (Operator and Driver baseline) and Tomas
- **When** a `ww_app` and an owner connection run UPDATE and DELETE and TRUNCATE on the table; the API key posts; a rule action posts; Omar posts; Tomas posts a body with source `import`
- **Then** every database statement is refused (WW001, WW002, truncate guard); the API key and rule are 403 `regulated_action_person_only` with `records.regulatedaction.refused` in its own unit; Omar is 403 (`refrigerant.create` missing); Tomas's `source` is ignored (`own`) and the row is `own`

### REF-09-AC6: replay five times, concurrent posts, isolation and rollback
- **Given** one operation id, two technicians posting to the same appliance at the same moment with different operation ids, a Bravo administrator and a failing audit writer
- **When** the same post is sent five times; the two posts run; Bravo posts for and reads the Alpha appliance id and the Alpha transaction id; a post runs with the failing audit writer
- **Then** one row exists and the five answers are 200 with the first body; both concurrent posts store a row and both appear in occurred-at order; Bravo gets 404 on all three with the same body as an unknown id; the failing audit writer leaves no row; negative controls NC1 (Tomas reads his own transaction, 200) and NC2 (a Bravo technician posts to a Bravo appliance, 200)

## Deferred

Reversal and correction (REF-14), reason codes (REF-12), the contractor service record (REF-11), the cylinder (REF-15), the leak-rate result in the response and on the screen (REF-18 to REF-23), the exceedance chain (REF-30, REF-41), retention periods (REF-64), the phone quick add and offline replay (REF-71, REF-72) and accepted imports (REF-69) are later rounds. The tap target and the field count of the phone form are owed human checks (Q14).
