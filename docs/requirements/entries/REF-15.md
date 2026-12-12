---
id: REF-15
title: "Cylinder register and reconciliation"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-15; grounding G2 (REF-15)"
tag: NET-NEW
decisions: ["RR5", "RR27", "RR28", "RR25"]
owner-overlap: "REF-09 (cylinder reference on the transaction, R1), REF-16 (disposition, this round), REF-68 (data-quality dashboard, R7), REF-71 (quick add cylinder pick, R7), INV-31 (lots), INV-08"
screens: ["Cylinders (list)", "Cylinder detail (balance, events, count)", "Refrigerant settings (tolerance)"]
components: ["refrigerant_cylinder", "refrigerant_cylinder_event", "CylinderService", "CylinderBalance", "pack setting refrigerant.cylinder_tolerance_oz", "GET /refrigerant/cylinders/variances", "refrigerant.cylinder.* events"]
---

# REF-15 - Cylinder register and reconciliation

## Requirement

A cylinder or lot record: ID or lot number; refrigerant type; condition (virgin purchased, recovered, reclaimed); disposable or refillable; size; purchase and receipt (INV); gross, tare and net weight at issue and return. Additions and recoveries reference a cylinder. A code check reconciles: pounds received plus pounds recovered in, minus pounds added to appliances and pounds returned or disposed, equals pounds on hand within an admin-set tolerance; a gap raises a data-quality item. Where an owner adds its own refrigerant, the purchase and the addition are both recorded.

Priority (F5 file): Should (Pack-1)

Source (F5 file): INV-31; S82 82.166(k); S82 82.157(l)(2)(vi); SME:CL, GH

Open question (F5 file): No source read requires cylinder or lot numbers on the owner's records; this is a practice control [INF] (Q13)

## Grounding

Tag: NET-NEW. The stock model has no lot, serial or container identity (bins are locations, `stock_location` M059:31-38; only `expires_on`, :533; found by `lot_number`, `container`, `cylinder` in migrations and `Modules.Inventory`: none). Units `lb`, `oz`, `kg` exist; UoM factors are `numeric(18,6)` so 1 oz = 0.0625 lb is exact once `lb` is scale 4 (R1).

- Data-quality: items are keyed (subject_type, subject_id) and the dashboard resolves the site through the subject ASSET (`KpiCompute.cs:20`); a cylinder has no asset; `data_quality_item_kind_check` is a closed list (M018, M051). F5-REF-15-2: R2 does not write `data_quality_item` rows; it exposes `GET /refrigerant/cylinders/variances` and the derived state, and R7 (RR25) shows them as the derived report source `pack_data_quality`.
- Count with who and when: a `count` event row with the snapshot of the expected balance, never an edit of a cylinder row (F5-REF-15-3).
- Fit with inventory: an optional `bin_id` and an optional `stock_transaction_id` link on a `receive` event; no stock posting is made from this table and none is made twice (the log and the stock ledger are two facts, G2 risk 6).
- Scope: practice control (Q13); kept small.

## Design

- Tables `refrigerant_cylinder` (M234) and `refrigerant_cylinder_event` (M235, append-only) of spec 2.4 and 2.5; the transaction references a cylinder through `cylinder_id` (FK added in M236). A reference to a cylinder is optional (recording is never blocked); a transaction without one is a data-quality item (R7).
- Event kinds: `receive` (purchase or receipt: pounds, supplier, invoice reference, optional stock link; where the owner adds its own refrigerant the purchase is a `receive` and the addition is the transaction), `weigh_out` and `weigh_in` (gross, tare, net, custodian: weights at issue and return, no effect on the balance), `count` (a weigh with the expected snapshot), `disposition` (REF-16), `variance_note` (explains a flagged count), and a reversal of any of them (row with `reverses_id`, once).
- Expected on hand = received + recovered in (transaction rows `recover` and `disposal_removal` with the cylinder) - added out (`add` rows) - disposed out (`disposition` except `held`); reversal rows cancel their originals. Pure `CylinderBalance` over exact decimals (scale 4). Negative expected is shown "overdrawn" and is not a block.
- Count: gross and tare (tare from the cylinder when not given), or net directly; `counted_net_lb`, the expected snapshot, `variance_lb = counted - expected`, `tolerance_lb` = `refrigerant.cylinder_tolerance_oz` / 16 (whole ounces, exact), `variance_flag = abs(variance) > tolerance` strictly. A flagged count writes `refrigerant.cylinder.variance_found` (who, when, expected, counted, variance, tolerance) and appears in the variance list until a `variance_note` references it.
- Cylinder row: code unique per organization (case-insensitive), type and class immutable; condition, size, tare, bin, notes updatable with a stale-write guard; retire with a reason (a retired cylinder takes no new transaction or event).
- Permissions: view, create (register, events), edit (update, retire, event reversal); the cylinder's home site scopes the list; a transaction at another site may reference the cylinder when the actor can view the cylinder's site.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: cylinder weights (gross, tare) belong on the cylinder record; they are a practice, not a rule, so label it that way [INF].
- Walter Fontaine [SME]: no source read requires cylinder numbers; if the register is wrong it must be visibly a practice control and never block a service entry [INF].
- Anil Raman [SME]: an append-only event list gives usage data per cylinder; do not edit a count, correct it by reversal [INF].

## Acceptance

### REF-15-AC1: 30 lb cylinder, 12.5 lb and 7 lb added, a count of 8 lb (source acceptance)
- **Given** Alpha, cylinder CYL-0042 (R-404A, virgin purchased, refillable, size 30.0000 lb, tare 8.0000 lb), tolerance `refrigerant.cylinder_tolerance_oz` 8 (0.5 lb), a `receive` of 30.0000 lb on 2027-04-01, Dana Okafor
- **When** Dana posts an addition of 12 lb 8 oz to appliance A (stored 12.5000 lb) and an addition of 7 lb to appliance B citing CYL-0042, and on 2027-04-10 records a count with net 8.0000 lb (gross 16.0000, tare 8.0000)
- **Then** the register shows expected on hand 10.5000 lb before the count; the count event stores expected 10.5000, counted 8.0000, variance -2.5000, tolerance 0.5000, `variance_flag` true, who and when; `refrigerant.cylinder.variance_found` is written once; the variance list shows it until a `variance_note` is recorded

### REF-15-AC2: tolerance edge is strict
- **Given** the same cylinder with expected 10.5000 lb and tolerance 0.5000 lb
- **When** counts of net 10.0000 lb, 9.9375 lb and 11.0000 lb are recorded on three separate days against the same expected snapshot
- **Then** 10.0000 (variance -0.5000) and 11.0000 (variance +0.5000) are not flagged, 9.9375 (variance -0.5625) is flagged; all three rows are stored

### REF-15-AC3: owner adds its own refrigerant (purchase and addition both recorded)
- **Given** no stock part for the refrigerant, a new cylinder CYL-0043 registered at Depot North
- **When** Dana records a `receive` of 25.0000 lb with supplier "Gulf Refrigerants" and invoice "INV-7731" and an addition of 6.0000 lb citing CYL-0043
- **Then** both rows exist with no stock transaction involved; expected on hand is 19.0000 lb; the transaction row carries `cylinder_id`

### REF-15-AC4: register rules and retirement (negative)
- **Given** CYL-0042 exists
- **When** Dana registers `cyl-0042` again, tries to change the refrigerant type of CYL-0042, retires CYL-0043 with the reason "Returned to supplier empty" and then posts an addition citing CYL-0043, and cites CYL-0042 (R-404A) on an R-410A addition
- **Then** the duplicate is 409 `cylinder_code_exists`, the type change is 422 (immutable), the post against the retired cylinder is 409 `cylinder_retired`, the R-410A addition is 422 `cylinder_type_mismatch`; nothing is written for the refused calls

### REF-15-AC5: a reversal cancels its original and is once
- **Given** the receive of 30.0000 lb on CYL-0042
- **When** Leo Marchetti (`refrigerant.edit`) reverses it with a reason, then reverses it again, while Dana (create only) tries a reversal
- **Then** the first succeeds and expected on hand drops by 30.0000 lb (the overdrawn flag appears), the repeat is 409, Dana is 403

### REF-15-AC6: replay and concurrency
- **Given** a `count` request with `Idempotency-Key` K5, and two technicians recording a count at the same moment
- **When** K5 is sent five times and the two counts race
- **Then** one event row and one audit row come from the five sends (200 on repeats); both racing counts are stored, each with the expected balance computed in its own transaction under the cylinder lock, and the variance list shows the unresolved ones

### REF-15-AC7: isolation with negative controls and non-person actors
- **Given** CYL-0042 at Alpha Depot North, Tess Whitfield (Bravo), Omar Haddad (Alpha, `refrigerant.view` at Depot South only) and an API-key actor
- **When** each calls `GET /refrigerant/cylinders/{id}`, `POST .../events`, `GET /refrigerant/cylinders/variances?siteId=<Depot North>` and a transaction post that cites CYL-0042
- **Then** Tess and Omar get 404 with the same body as an unknown id (the list is empty for Omar), a Bravo cylinder id on an Alpha transaction is 404, the API-key actor is 403 with an audited refusal; negative controls NC1 (Dana reads, 200) and NC2 (Dana records an event, 201)

### REF-15-AC8: audit completeness
- **Given** the register, update, retire and event calls above with a failing audit writer injected one at a time
- **When** each write is attempted
- **Then** each write is rolled back with its audit row (no event row without its `refrigerant.cylinder.*` row); with the writer healthy each write has exactly one catalogued row

## Deferred

Lot-level purchasing and costing, a stock bin posting from the register, label printing and the data-quality dashboard item (R7, REF-68) are not built. The disposable-cylinder heel record is REF-17 (Could, deferred). The count tolerance default (8 oz) is a practice value, not a rule.
