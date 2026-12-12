---
id: REF-12
title: "Reason codes that change the calculation"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R2"
status: Resolved
source: "F5 file row REF-12; grounding G2 (REF-12)"
tag: PARTIAL
decisions: ["RR5", "RR7", "RR4"]
owner-overlap: "REF-09 (record, R1), REF-13 (seasonal variance, this round), REF-14 (recoding by correction, this round), REF-19/REF-20 (exclusion inputs), REF-23 (result states and screens, R3), REF-68 (retrofit-then-exceedance data-quality item, R7)"
screens: ["Add refrigerant (reason select and text)", "Transaction detail (requested code and the code the calculation used)"]
components: ["refrigerant_transaction (reason_code, reason_text)", "config_lists refrigerant_addition_reason, refrigerant_removal_reason", "calculation parameter exempt_reasons / exempt_counts_in_sum / exempt_resets_day_count", "refrigerant.transaction.exempted, refrigerant.transaction.recoded"]
---

# REF-12 - Reason codes that change the calculation

## Requirement

Each addition has a reason: leak service, initial charge on a new installation, immediately after a retrofit, seasonal variance, other. The leak rate is not calculated for the middle three; the record shows why. Choosing one of them needs a reason text and is audited.

Priority (F5 file): Must (Pack-1)

Source (F5 file): S84 84.106(b); S82 82.157(b); SME:CL

Open question (F5 file): Do exempt additions still count in later rolling sums? (Q10)

## Grounding

Tag: PARTIAL. Config lists for reasons are built (`PackConfigLists.cs:26`; the ledger already carries `reason_code_id`, M059:524); the calculation branch is new inside the new calculation classes.

- A calculation returns a string dictionary (`CalculationContracts.cs:170`), so `state` is expressible; an invalid or missing REQUIRED input throws `CalcInputException` and is a 422 (`CalculationServices.cs:100-128, 678-688`). So "not required" and "unknown" cannot come from throwing: those inputs are `Required: false` and the calculation returns `state`.
- Exemption means "no rate and no event", not "no run" (F5-REF-12-1): a run is stored with `state = not_required` so the audit trail and the recode path (supersession, `CalculationServices.cs:465-503`) exist; recoding "new installation" to "leak service" is a correction (REF-14), which queues the recompute of later runs.
- Parameters are strings only (`ck_calc_parameter_set_strings`, M084:46), so the exempt list is one canonical comma text in the parameter set; which codes are exempt, and whether they count in later sums, are content data with a citation (F5-REF-12-2), not code.

## Design

- Closed code vocabulary (the arithmetic keys on the codes): additions `leak_service`, `new_installation`, `post_retrofit`, `seasonal_variance`, `other`; removals `seasonal_removal`, `leak_service_removal`, `retrofit_removal`, `other_removal`. Labels are config lists. Columns `reason_code` (the requested code) and `reason_text` on `refrigerant_transaction` (M232); the code the calculation used is the run input `reason_code` (it differs from the requested one only after a failed seasonal check, REF-13), because the append-only row stores no result, CHECK: an addition needs a code; a code other than `leak_service` needs a reason text of 3 to 500 characters.
- Exempt codes are the parameter `exempt_reasons` (shared base item of the shipped parameter sets, shipped as `new_installation,post_retrofit,seasonal_variance` with a citation, `unverified`). Annualizing: `exempt_resets_day_count` (default true); rolling: `exempt_counts_in_sum` (default true). Both are Q10 and marked for a practitioner.
- Order of precedence in the calculation: voided, exempt, before effective date, rule set none, unknown reasons, then the arithmetic (spec 2.6). An exempt addition therefore shows "calculation not required: new installation" (state reason `exempt_reason`; the code is the input `reason_code`, shown beside it) and is excluded from rate inputs only where the content says so.
- Recode: a correction (REF-14) with a new `reason_code`; audit `refrigerant.transaction.recoded` (old and new code, text). An exempt choice at posting writes `refrigerant.transaction.exempted`.
- The calculation runs for the posting person only; rules, AI, imports, sync and API keys cannot run or alter it (K507).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: an addition made right after a retrofit is coded "leak service" by habit; the pack calculates and may report an exceedance the source says is not required. Recoding must be audited, and she wants a data-quality item for an exceedance within seven days of a retrofit event (R7 reads `reason_code` and the retrofit record) [INF].
- Walter Fontaine [SME]: a reason code that removes a result from the rate is a regulated choice; text and actor must be on the record, and the original must stay visible after a recode [INF].

## Acceptance

### REF-12-AC1: new installation shows "not required" and recoding triggers the calculation (source acceptance)
- **Given** Alpha, appliance RTU-12 circuit A (comfort cooling, rule set 84.106, full charge 100.000 lb from 2027-01-01), site method annualizing, parameter sets approved, Dana Okafor
- **When** on 2027-02-01 Dana posts an addition of 40.0000 lb with `reasonCode` new_installation and `reasonText` "Initial charge after install", and on 2027-02-03 corrects it to `leak_service` with the reason "Mis-coded, unit was a leak top-off"
- **Then** the first run is `state = not_required` with `state_reason = exempt_reason` and no `rate_percent`; the original row, the reversal row and the new row all stay visible; the new run is stored and its result is computed (days 365, first use: 40.00 percent, over the 10 percent comfort cooling limit, so `exceeds`); `refrigerant.transaction.exempted` and `refrigerant.transaction.recoded` are written

### REF-12-AC2: a coded exempt addition needs a reason text (negative)
- **Given** the same appliance
- **When** Dana posts an addition with `reasonCode` post_retrofit and no `reasonText`, and one with `reasonCode` other and `reasonText` "x"
- **Then** both are 422 on `reasonText` (3 to 500 characters), no row, no run; a direct insert violating the CHECK is refused by the database

### REF-12-AC3: exempt additions in later sums follow the content flags
- **Given** rolling method, comfort cooling, full charge 100.000 lb, an exempt `new_installation` addition of 30.0000 lb on 2027-02-01 and a `leak_service` addition of 5.0000 lb on 2027-03-01, parameter `exempt_counts_in_sum` true in the approved set
- **When** the second addition is posted, then a new approved parameter-set version with `exempt_counts_in_sum` false takes effect from 2027-04-01 and a third `leak_service` addition of 2.0000 lb is posted on 2027-04-05
- **Then** the second run sums 35.0000 lb (35.00 percent); the third run sums 7.0000 lb under the new set (7.00 percent, does not exceed); each run stores the parameter set version it used and the second is not restated by the change

### REF-12-AC4: blank full charge or missing category is unknown, never zero
- **Given** appliance WALKIN-3 circuit 1 with no `ref_full_charge` value and `ref_category` set
- **When** Dana posts a `leak_service` addition of 8.0000 lb
- **Then** the row is saved, the run is `state = unknown`, `state_reason = full_charge_missing`, there is no `rate_percent`, `rate_percent_exact` or `exceeds_flag` key, no `calc.limit_exceeded` event, and the screen shows "unknown"; the same with the charge set and no category gives `category_missing`

### REF-12-AC5: replay and concurrency of a coded post
- **Given** one post request with `Idempotency-Key` K2 and reason `new_installation`
- **When** the request is sent five times, and two technicians post additions for the same appliance at the same moment
- **Then** the five sends give one row, one run and one `refrigerant.transaction.exempted` row; the two concurrent posts are serialized by the appliance lock so the second run sees the first as a prior

### REF-12-AC6: isolation and non-person actors
- **Given** Alpha's appliance, Tess Whitfield (Bravo) and an API-key actor of Alpha
- **When** Tess posts an addition to Alpha's appliance id, and the API-key actor posts an addition with reason `new_installation`
- **Then** Tess gets 404 (same body as unknown), nothing is written; the API-key actor is refused for the calculation (`calculations.run.refused`, `calculation_actor_not_allowed`) and no run exists; negative controls NC1 (Dana posts, 201) and NC2 (Dana reads the row, 200)

## Deferred

The screens' wording per result state and the exceedance consumer are R3 (REF-23). The "exceedance within seven days of a retrofit" data-quality item is R7 (REF-68). Customer-defined extra reason codes are not offered (the vocabulary is closed because the arithmetic keys on it).
