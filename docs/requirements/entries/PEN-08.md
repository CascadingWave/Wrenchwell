---
id: PEN-08
title: "Exact decimal quantities (verify and test)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-08; Module K PEN-08; CG-05; F5 CG6; REF-09, 15, 18"
tag: REUSE
decisions: ["D3", "D2", "D28", "D31", "PK1"]
owner-overlap: "INV-01 (built, carries PEN-08 in its decisions and AC6), INV-11, PEN-06 calculation parameters, AM-17 (wording only, R6), StockMath"
screens: []
components: []
---

# PEN-08 - Exact decimal quantities (verify and test)

## Requirement

Full source text: "**Exact decimal quantities.** Stock and calculation quantities are stored as exact decimals with a declared scale (never binary floating point). Unit conversions (for example pounds and ounces) use exact factors held as data, with a rounding rule per calculation. **Acceptance:** adding 0.1 lb ten times gives exactly 1 lb; 16 oz converts to exactly 1 lb. *Check first:* INV-01 says \"unit of measure with conversions\" and does not state exactness"

## Grounding

- Tag: REUSE. Built in Run 5 (M059). This entry builds no stock code. It adds the named tests that are missing and verifies the calculation side. The only new piece, "a rounding rule per calculation", is part of the PEN-06 parameter set.
- Exact types: M059:8 "numeric(18,4) quantities, numeric(18,6) factors, numeric(14,4) USD"; `part_uom_conversion.factor_to_base numeric(18,6) CHECK (> 0)` (M059:224); `stock_transaction.quantity_base` and `entered_quantity numeric(18,4)` (:520-521); `stock_balance.on_hand numeric(18,4)` (:642); `unit_of_measure.scale smallint CHECK (scale BETWEEN 0 AND 4)` (:94-103); `work_order_part_line.issued_quantity numeric(18,4)` (M060:33-34).
- Code: `StockMath.ToBase` (`StockMath.cs:25-33`) throws 422 `conversion_not_exact` unless the rule `allow_inexact_conversion` is set; `RoundHalfAway` uses `MidpointRounding.AwayFromZero` (:17); factor scale check `PartService.cs:239`; baseline units lb, kg, oz have scale 3 (`InventoryBaseline.cs:21`).
- Tests that exist: `Run5StockMathTests.cs:19-30` (ten times 0.1 lb sums to exactly 1.0000; scoop factor 0.100000); structural ban on `double|float|Double|Single` in Inventory and Purchasing (`Run5RoundR1Tests.cs:324-340`).
- SAF-K1-21: the core INV-01 text still does not state exactness, but the built entry `INV-01.md` carries PEN-08 in its decisions and AC6. Resolution: no change here; AM-17 (wording only) is round R6.
- SAF-K1-22: "16 oz converts to exactly 1 lb" is mechanically true (factor 0.0625 fits numeric(18,6); base lb scale 3) but no test names oz and lb, and no oz-to-lb conversion row is seeded (conversions are per part). Resolution: add the named test with a fixture part conversion; seed nothing (D30).
- SAF-K1-23: calculation quantities outside stock have no declared scale. Resolution: PEN-06 stores every input and result as a string with a declared scale and a rounding rule in the parameter set.

## Design

Verify-and-test task (no migration, no endpoint, no screen):
- Unit tests `Run9/ExactDecimalTests` (names pinned): `TenTimesPointOneLbIsExactlyOne`, `SixteenOzIsExactlyOneLb` (fixture part, factor 0.062500), `OneOzIsRefusedAsInexactAtScale3`, `RoundingModesHalfAwayAndHalfEven` over the same input set the calculation module uses (shared `DecimalRounding` helper, no second implementation: the Calculations module calls `StockMath.RoundHalfAway` for mode half_away_from_zero and `Math.Round(..., MidpointRounding.ToEven)` for half_even).
- Structural: the Run 5 ban on binary floating point is extended to `Wrenchwell.Modules.Calculations` and its Contracts project (and to the calculation-related Work and Scheduling files), with a detector control file; plus a test that no calculation JSON field in `calc_run` is a JSON number (PEN-06 CHECK).
- Integration: one end-to-end stock receipt of 16 oz against a part whose base unit is lb checks `quantity_base` "1.0000" in `stock_transaction`.

Audit and retention: existing `inventory.stock.received` and `inventory.conversion.added`; no new event, table or record type. RS: audit (verified, not changed).

Protected attributes: unit scale and conversion factors (data); unchanged.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Gwendolyn Hebert [SME]: a storeroom clerk adding refrigerant in pounds and ounces must never see a drifting total; the test is the evidence.
- Colette Landry [SME]: refrigerant quantities are reported to a precision of ounces; a conversion that would need more decimals than the unit allows must stop, not round silently.

## Acceptance

### PEN-08-AC1: Adding 0.1 lb ten times gives exactly 1 lb (source acceptance)

- **Given** a part with base unit lb (scale 3) and ten receipts of 0.1 lb each into storeroom "Main"
- **When** the balance is read
- **Then** `on_hand` is exactly 1.0000 (numeric, never 0.9999999), and the test `TenTimesPointOneLbIsExactlyOne` passes against the database

### PEN-08-AC2: 16 oz converts to exactly 1 lb (source acceptance)

- **Given** part "R-410A cylinder" with base unit lb and a conversion of oz with `factor_to_base` 0.062500
- **When** 16 oz is received
- **Then** `quantity_base` is 1.0000 lb, `entered_quantity` 16.0000 oz, and `inventory.stock.received` is audited in the same transaction

### PEN-08-AC3: An inexact conversion is refused (negative)

- **Given** the same part, base lb at scale 3, and the rule `allow_inexact_conversion` off
- **When** 1 oz is received (0.0625 lb would need 4 decimals)
- **Then** the call is refused 422 `conversion_not_exact` ("This quantity does not convert exactly to the base unit of the part (it would need more than 3 decimals)") and nothing is stored, no audit row is written

### PEN-08-AC4: Rounding rule per calculation (parameter data)

- **Given** parameter sets for calculation `ratio_annualized` v1, one with rounding half_away_from_zero scale 3 and one with half_even scale 3, and an unrounded result of 0.0025
- **When** a run is stored with each
- **Then** the results are "0.003" and "0.002", the rounding mode and scale are stored in the run's parameter set, and an unknown mode is refused 422 at parameter set save

### PEN-08-AC5: No binary floating point in stock or calculation code (structural)

- **Given** the structural scan over Inventory, Purchasing and Calculations sources with a planted fixture file containing a `double`
- **When** the suite runs
- **Then** the real tree passes and the fixture makes the scan fail (detector control)

### PEN-08-AC6: Tenant isolation with a negative control

- **Given** stock transactions of organizations A and B for the same part number
- **When** a user of B reads A's transaction id, and A's own user reads it (negative control)
- **Then** B gets 404 `not_found` and sees no row or count; A reads it with the exact quantities

## Deferred

None. The core INV-01 wording (AM-17) is applied in round R6.

## Resolution (Run 9 R1a)

- Evidence: red tests at commit 001e535 (QA): `backend/tests/Wrenchwell.Tests.Unit/Run9/ExactDecimalTests.cs` (PEN-08 AC1 to AC4),
  `backend/tests/Wrenchwell.Tests.Integration/Run9/ExactDecimalStockTests.cs` (AC1, AC2, AC3, AC6), the float/double ban over the
  Calculations module in `backend/tests/Wrenchwell.Tests.Structural/Run9RoundR1CalcTests.cs` (AC5); the stock tests passed on the
  existing Run 5 code (verify-and-test, as expected); the rounding rule per parameter set (AC4) is built in the R1a code commit.
- Disposition: resolved, verified by the automated suites (unit, structural, integration); no screen.
