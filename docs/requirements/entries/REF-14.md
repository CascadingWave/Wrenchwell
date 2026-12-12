---
id: REF-14
title: "Transactions are append-only; corrections never overwrite (reversal and new entry)"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-14; grounding G2 (REF-14)"
tag: PARTIAL
decisions: ["RR5", "RR7", "RR27", "RR28"]
owner-overlap: "REF-09 (record and table, R1), REF-12 (recode), REF-13 (seasonal runs), REF-23/REF-24 (results and restatement display, R3), REF-36 (start-record correction and clocks, R4), REF-65 (addenda only, R6), REF-69/REF-72 (import and offline replay, R7), INV-11, WOM-30, PLT-22"
screens: ["Appliance service log (Reverse, Correct)", "Transaction detail (lineage)"]
components: ["refrigerant_transaction (reverses_id and corrects_id from R1; reason_text, cylinder_id from R2; R1 and R2 triggers)", "RefrigerantReversalService", "POST /refrigerant/transactions/{id}/reverse", "POST /refrigerant/transactions/{id}/correct", "ICalculationRunner.SupersedeAsync", "refrigerant.transaction.reversed / corrected"]
---

# REF-14 - Transactions are append-only; corrections never overwrite

## Requirement

Changing the date, quantity, type or appliance of a posted transaction creates a reversal and a new entry with a reason; both stay visible. Every correction triggers recalculation (REF-24).

Priority (F5 file): Must (Pack-1)

Source (F5 file): INV-11; WOM-30; PLT-22; SME:CL, WF

Open question (F5 file): The transaction types in INV-11 do not include add-to-appliance or recover-from-appliance (CG9)

## Grounding

Tag: PARTIAL. The mechanism exists in the stock ledger but does not fit; the pack-own append-only table (RR5) is the fit.

- `stock_transaction` is append-only with reversal as an `adjust` row (`M059:49-50, 516, 551-552`; trigger `M093:78-98`; `StockService.cs:123-159`). CG9 is stale: PEN-18 pack transaction types exist (M093). But the ledger has no occurred-at (`recorded_at DEFAULT now()` only, M059:536), needs a part and a bin on every row (M059:517-519), reverses the whole remaining row only (`StockService.cs:154-159`) and refuses a reversal of a document-sourced row (:134-142). M059 is frozen. F5-REF-14-1: the stock ledger cannot carry the regulated service record; no double posting.
- The calculation layer supports corrections natively: a run is never edited; `SupersedeAsync` creates a new run on the same root with `supersedes_run_id` and a required reason and queues the recompute of later runs (`CalculationServices.cs:465-503`; `ux_calc_run_supersedes` M084:150). F5-REF-14-3: a reversal supersedes the addition's run with `voided = true`; the new entry is a fresh run on its own root.
- The recompute job restates later runs in occurred-at order (`CalculationServices.cs:527-562`) each worker cycle.

## Design

- Reversal row: a new `refrigerant_transaction` row with `reverses_id`, the original's appliance, kind, quantity, type, cylinder and site (R1 trigger `tg_refrigerant_transaction_check` refuses anything else; R2 adds the same-cylinder check), `reason_text` of 10 to 500 characters, `reason_code` NULL. Unique partial index: a row is reversed once. A reversal is never reversed.
- Correction: `POST .../correct` is a reversal plus a new row (`corrects_id` = the original) in ONE database transaction, with the new values passing every posting guard (REF-12, REF-13, REF-11, cylinder checks). Any failure rolls back both. Rows keep their original ids; nothing is updated. Both rows, the original and the new entry, stay visible with who and why.
- Calculation: the original's leak-rate run and seasonal run (if any) are superseded with the original inputs plus `voided = true` and the reason; the new entry posts a fresh run (a new root, so the exceedance event and its start reference are new; whether an earlier clock is corrected is R4). Later runs of the series restate through the PEN-09 recompute; the screen says "restating" until it finishes.
- Permissions: `refrigerant.create` at the site for a row the actor recorded; `refrigerant.edit` for another person's row; the technician baseline can fix his own typo. A non-person actor is refused with an audited refusal.
- Idempotency: `Idempotency-Key` on both routes; a replay returns the first result (200); a different body with the same key is 409.
- Appliance change: a correction that moves the entry to another appliance voids the run in the old series and runs in the new one (different site gives a new series, spec risk 1).
- Audit: `refrigerant.transaction.reversed`, `refrigerant.transaction.corrected`, `refrigerant.transaction.recoded` (recode only), plus the `posted` row of the new entry, all in the same transaction.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: a tech types 8 instead of 18; the fix must show the original, the reversal and the new entry, and the rate must follow [INF].
- Walter Fontaine [SME]: an engineer who "deletes a mistaken addition" must not be able to; the only way out of a wrong row is a visible reversal with a reason [INF].
- Anil Raman [SME]: a restated rate must not silently change a KPI; the old run stays and carries the restating run's id (REF-24, R3) [INF].

## Acceptance

### REF-14-AC1: 8 lb typed instead of 18 lb (source acceptance)
- **Given** Alpha, appliance WALKIN-3 circuit 1 (commercial refrigeration, rule set 84.106, full charge 100.000 lb), site method rolling average, parameter set `refrigerant.84_106.commercial_refrigeration.rolling` approved with limit 20, a posted addition of 5.0000 lb on 2027-01-01 and a posted addition of 8.0000 lb on 2027-03-01 (Dana Okafor)
- **When** on 2027-03-02 Dana corrects the 2027-03-01 row to 18.0000 lb with the reason "Typed 8, tank gauge showed 18"
- **Then** three rows exist for the entry: the original 8.0000 lb, a reversal row (`reverses_id` = original, same quantity, the reason) and the new 18.0000 lb row (`corrects_id` = original); the original run (13.00 percent, does not exceed) is superseded with `voided` true, the new run is 23.00 percent and `exceeds` (`exceeds_flag` 1, `calc.limit_exceeded` emitted once); the log shows all three with who and why; `refrigerant.transaction.corrected` is written once

### REF-14-AC2: a reversal alone, and a reversal cannot be reversed or repeated (negative)
- **Given** a posted addition and Dana's reversal of it with the reason "Entered on the wrong unit"
- **When** Dana reverses the same row again, reverses the reversal row, and sends a reversal with a reason of 4 characters on another row
- **Then** the first two are 409 (`already_reversed`, `reversal_of_reversal`), the third is 422 on `reason`; no rows are added; a direct insert of a reversal with a different quantity is refused by the trigger

### REF-14-AC3: the correction is atomic
- **Given** a posted addition of 8.0000 lb at Depot North
- **When** Dana corrects it to a new row that is invalid (a `cylinderId` of a retired cylinder), then with a failing audit writer injected
- **Then** both attempts leave no reversal row, no new row, no superseded run and no audit row; the original row and run are unchanged

### REF-14-AC4: a back-dated correction moves a later rate (restatement in occurred-at order)
- **Given** additions of 5.0000 lb on 2027-01-01, 4.0000 lb on 2027-02-01 and 3.0000 lb on 2027-03-01 (rolling, charge 100.000 lb, runs 5.00, 9.00, 12.00 percent)
- **When** the 2027-01-01 row is corrected to 10.0000 lb
- **Then** after the recompute job the 2027-02-01 and 2027-03-01 runs are superseded by runs of 14.00 and 17.00 percent in occurred-at order, each old run stays readable with the run that restated it, who (system job) and why, and no later row is edited

### REF-14-AC5: replay and concurrency
- **Given** a reversal request with `Idempotency-Key` K4, and two technicians reversing the same row at the same moment
- **When** K4 is sent five times, and the two reversals race
- **Then** the five sends give one reversal row, one superseded run and one `refrigerant.transaction.reversed` row (200 on repeats); in the race exactly one succeeds (201) and the other is 409 `already_reversed`; two corrections of one row at once give one winner and one 409

### REF-14-AC6: permissions, DB immutability, isolation
- **Given** Dana's row, Omar Haddad (technician, same site, `refrigerant.create` only), Leo Marchetti (`refrigerant.edit`), Tess Whitfield (Bravo) and an AI actor
- **When** Omar reverses Dana's row, Leo reverses it, Tess calls reverse and correct on its id, the AI actor posts a reversal, and a direct UPDATE or DELETE on the table is tried by `ww_app`
- **Then** Omar is 403, Leo succeeds, Tess gets 404 (same body as unknown), the AI actor is refused with an audited refusal, the UPDATE and DELETE are refused by the database; negative controls NC1 (Dana reverses her own row, 201) and NC2 (Leo reads the lineage, 200)

### REF-14-AC7: the audit trail is complete
- **Given** the correction of AC1
- **When** an auditor reads the audit rows for the three transaction ids and the two runs
- **Then** there is one `refrigerant.transaction.posted` for each posted row, one `refrigerant.transaction.reversed`, one `refrigerant.transaction.corrected` (original, reversal and new ids, changed fields, reason, actor), `calculations.run.superseded` for the old run and `calculations.run.completed` for the new one, all with the same request id

## Deferred

The display of the restatement history and the admin notification of status changes are R3 (REF-24). The effect of a correction on a running repair clock and the start-record correction decision are R4 (REF-36). Import and offline paths post through the same service (R7).
