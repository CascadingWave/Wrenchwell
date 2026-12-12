---
id: FDA-27
title: "Tolerance comparison calculated by the system, formula shown"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-27 (F2.5); grounding G5 (FDA-27); Addendum PD26"
tag: PARTIAL
decisions: ["PD26", "DG2", "DI4", "DI6", "PEN-06", "RR7"]
owner-overlap: "FDA-26 (the record that stores the runs), FDA-28 (the out-of-tolerance trigger), FDA-52 (R8 packet prints the formula text), Q13 (metrologist)"
screens: ["inventory/calibration/new (point entry)", "inventory/calibration/:id (formula beside the result)"]
components: ["ToleranceCompareV1 (Wrenchwell.Modules.Calculations)", "calculation_parameter_sets food.calibration.tolerance_compare", "calculation_test_vectors (12)", "calibration_point.found_run_id, left_run_id, found_limit, left_limit (M306)", "ICalculationRunner"]
---

# FDA-27 - Tolerance comparison calculated by the system

## Requirement

The customer enters the tolerance (value and unit, or percentage of reading). The system computes the difference from the reference and shows pass or fail. The calculation is deterministic and its formula is shown beside the result (DG2, DI4). Rounding rule: to be set with a practitioner. Acceptance (F2): for a test set of readings and tolerances, the result matches a spreadsheet check; AI never computes or edits the result. Priority: Must (Pack-1). Source: 21 CFR 117.305(b) as cited in F2 (actual values); DI4; DG2. Core gap CG3 is refuted (a calculation registry exists); the gap is the per-record tolerance as an input and the percent modes. Open question Q13: rounding, percent of reading versus percent of span.

## Grounding

Tag: PARTIAL. Source: G5 FDA-27, re-verified.

- Registry `ICalculation`; `difference_from_reference` v1 is absolute only, the tolerance a parameter, the exact difference compared (`Calculations/Calculations.cs:57-80`, re-read). A run needs a site, an occurred time, an approved parameter set in force and a subject of kind work order, asset or pack record at the run's site; AI, rule, service account, contact and operator actors are refused (K507) (`Calculations/CalculationServices.cs:378-411`, re-read).
- The calibration point does not use the registry: `InTolerance` is a private static, plus and minus absolute, no formula stored, no percent modes (`CalibrationService.cs:315`; `M065` `ck_calibration_point_found`, re-read).
- A pack parameter set is drafted at switch-on and approved by a person (`CalculationParameterSetsMaterializer`, re-read).

## Design

- New `ToleranceCompareV1` (name `tolerance_compare`, version 1), exact `decimal` only, the structural float scan extended to the file. Inputs `reading`, `reference`, `tolerance_mode` (`absolute`, `percent_of_reading`, `percent_of_span`; no default), `tolerance_value`, `span` (optional). Parameters from the approved set: `compare_rounding` (`exact`, `round_half_away`, `round_half_even`) and `rounding_scale`. Results `difference`, `abs_difference`, `limit`, `within_tolerance`, `formula_text`. Definition and 12 golden vectors in spec 3.5: `within` is `abs_difference <= limit` (inclusive), compared exact; only the displayed difference follows the rounding set; percent of reading takes the reading being judged as its base; percent of span takes the entered span.
- The calibration service runs it per point for the as-found and, when present, the as-left; the run ids, the exact limits and the boolean flags are stored on the point; the database re-checks each flag against the stored exact limit (`ck_calibration_point_run_limits`), so a flag that disagrees with its values cannot be stored. A client-sent flag is never read.
- The rounding rule is data: a parameter set shipped as a draft labelled unverified, default `exact`, approved by a person before the first calibration; until then entry answers `calc_no_parameter_set`.
- A change of definition is `tolerance_compare` version 2; stored runs are never recomputed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Calibration lens (Anil Raman persona): percent of reading versus percent of span changes the answer for the same data, so the formula must show on the record; he cannot settle rounding and asks for a metrologist before this is built as final [SME]. Floor lens (Rosalie Thibodeaux persona): show the tolerance beside the entry and pick the mode from a list [SME].

## Acceptance

### FDA-27-AC1: results match the spreadsheet and the formula is shown
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, the tolerance parameter set approved with `exact`, and a draft record for TH-12 by Dana Ortiz
- **When** she enters points: absolute reading 100.500000 reference 100.000000 tolerance 0.500000; percent of reading reading 102.300000 reference 100.000000 tolerance 0.5; percent of span reading 50.300000 reference 50.000000 span 200.000000 tolerance 0.2
- **Then** the results are pass (boundary inclusive), fail (limit 0.511500000000, difference 2.300000000000) and pass (limit 0.400000000000), each equal to the spreadsheet column in the golden file, and the record shows each run's formula text beside its result

### FDA-27-AC2: the stored flag is the run's result and cannot be tampered with
- **Given** a saved draft point whose run said `within_tolerance false`
- **When** a request body carries `foundInTolerance true`, and a direct database update sets the flag true as the application role
- **Then** the body field is ignored and the flag stays false, and the database update fails the CHECK against the stored exact limit

### FDA-27-AC3: refusals (negative)
- **Given** the cases below and the parameter set still in draft
- **When** a point is entered with no mode, with percent of span and no span (or span 0), with tolerance -0.5, with 120 percent, and an automation rule, an AI request and an API key service account each try to run `tolerance_compare`; then the set is still unapproved when Dana saves a point
- **Then** each bad input is 422 naming the field (`tolerance_mode_required`, span, tolerance), the three non-person run attempts are refused 403 `calculation_actor_not_allowed` with nothing stored, and the draft-set case answers 422 `calc_no_parameter_set` with the message "The calibration tolerance rule has not been approved yet"

### FDA-27-AC4: determinism, replay and isolation
- **Given** a stored run, the same inputs run again, a record body naming a Bravo calculation run id, and Nadia Cole (administrator of Bravo)
- **When** the run is replayed through the replay view, the Bravo id is posted on a point, and Nadia reads the Alpha run
- **Then** the replay matches the stored results and hash, the stored run is never edited, the Bravo run id is refused (composite key; never stored), Nadia gets 404; control: Wei Chen at Plant 1 reads the run, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA27_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
