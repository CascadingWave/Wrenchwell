---
id: HCF-25
title: "Elapsed time in whole minutes across a daylight-saving change (impairment_elapsed v1)"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R2"
status: Resolved
source: "F6 file row HCF-25 (H-C); grounding G3 (HCF-25); Addendum HR8"
tag: PARTIAL
decisions: ["HR6", "HR8", "DI4 (arithmetic is never a model)", "RS (seconds compared, minutes shown)"]
owner-overlap: "HCF-20 (over-limit comparison), HCF-19 (open duration), HCF-24 (restoration instant), HCF-28 (board column), HCF-29 (offline instants)"
screens: ["healthcare/impairments/:id (elapsed)", "healthcare/impairments/board"]
components: ["ICalculation impairment_elapsed v1 (Modules.Calculations)", "ImpairmentElapsedMath (static helper)", "calculation_test_vectors (golden vectors)", "GET /healthcare/impairments/{id}/elapsed"]
---

# HCF-25 - Elapsed-time arithmetic

## Requirement

**Elapsed-time arithmetic.** Duration is elapsed time between two instants (start occurred-at to end occurred-at, or to now while open), counted in minutes, not the difference of two clock readings, so a daylight-saving change inside the interval does not add or remove an hour. Both ends use server time of record where the entry is made online; displays use the site time zone. Arithmetic is deterministic code, never a model (DI4). Acceptance (F6): given a start at 00:30 on the night clocks go back one hour and an end at 09:30 the same morning, then the duration shows 10 hours, not 9. Priority: Must (Pack-1). Source: PLN-09, DE4, WOM-42; DI4. Open question: none.

## Grounding

Tag: PARTIAL. F6 gap HG8 ("PLN-09 states date arithmetic only") is stale for clock instants; a small calculation is missing.

- `ClockInstantMath.ComputeDueInstant` "counts real hours, not clock time" and `ShiftInstant` (`Work.Contracts/ClockRun9Contracts.cs:68-86,117-121`); pinned by `Tests.Unit/Run9/ClockInstantMathTests.cs:81` (23:00 CDT + 10 h = 08:00 CST) and `Run9/Data/clock_hour_cases.json:5`.
- The registry: `ICalculation {Name, Version, Descriptor, Calculate}` (`Calculations.Contracts/CalculationContracts.cs:162-171`); a pack never supplies one (code only, same file :158-161); duplicates refused (`Calculations/Calculations.cs:106-124`); value types decimal, integer, date, text, bool (`CalculationContracts.cs:12-20`); runs append-only, user and system_job actors only.
- No elapsed or duration calculation exists (not found by `elapsed|duration` in `Modules.Calculations`); no instant value type, so instants pass as ISO UTC text.

## Design

- `ImpairmentElapsedMath.Compute(startAt, endAt?, now, limitHours)`: UTC `DateTimeOffset` subtraction in whole seconds; minutes = seconds / 60 truncated; `over_limit = elapsed_seconds > limit_hours * 3600` (strict); integers only (no float; the Run 14 structural no-float scan is extended to the file).
- `impairment_elapsed v1`: inputs `start_at`, `end_at` (ISO UTC text); parameter `limit_hours` supplied by the caller from the organization's materialized clock template version (NOT a calculation parameter set: the number 10 keeps one owner, HR6); results `elapsed_seconds` (integer), `elapsed_minutes` (integer), `over_limit` (bool). One calc run is written on the restoration entry and its id stored in `calc_run_id`; a correction by addendum writes a superseding run.
- Open impairments use the same helper at read with `now` = the database clock; no calc run per refresh; the board's `elapsed_minutes` and `over_limit` are read-time values.
- Server time of record is the DB clock; offline entries use the stored occurred-at (HCF-29); display uses the site time zone (`GET .../elapsed` returns UTC instants, seconds, minutes and the local labels).
- Golden vectors (`calculation_test_vectors`): 10:00:00 exact, 10:00:01, 10:01:00, fall-back 2027-11-07 America/Chicago 00:30 CDT to 09:30 CST, spring-forward 2027-03-14 00:30 CST to 10:30 CDT. No model call anywhere.

## SME lens notes

AI persona lenses, not experts. Planner lens: a start at 00:30 and an end at 09:30 on the fall-back night read 9 hours on the wall clock and are 10 hours of real time [SME]. Life-safety lens: the literal "more than 10 hours" compares exact elapsed time; minute truncation is display only (Ruling for Scott).

## Acceptance

### HCF-25-AC1: fall-back night is 10 hours
- **Given** site time zone America/Chicago, a record with `start_at` 2027-11-07 00:30 CDT (05:30 UTC) and restored at 09:30 CST (15:30 UTC)
- **When** the restoration is recorded and the calculation runs
- **Then** `elapsed_seconds` is 36000, `elapsed_minutes` is 600, the screen shows "10 hours 0 minutes" (not 9), `over_limit` is false, and one `calc_run` row exists with the inputs, parameter 10 and results

### HCF-25-AC2: exactly 10:00 is not over; 10:01 is over; spring-forward is shorter
- **Given** starts of 2027-06-15 08:00 (CDT) and the spring-forward start 2027-03-14 00:30 CST
- **When** the helper runs for ends 18:00:00, 18:00:01, 18:01:00 and for the spring record end 10:30 CDT
- **Then** the first is 36000 s not over, the second 36001 s over, the third 36060 s over, and the spring record is 32400 s (9 hours) not over

### HCF-25-AC3: open duration at read; no calc run per refresh
- **Given** an open record started 2027-06-15 08:00 and the board read at 12:30 and again at 12:31
- **When** the board and `GET .../elapsed` are called ten times
- **Then** the values are 270 and 271 minutes, computed at read, and the count of `calc_run` rows for the record stays 0 until the restoration entry

### HCF-25-AC4: arithmetic is code, never a model (negative)
- **Given** the structural scans
- **When** they run over the calculation file and over the AI caller's tool list
- **Then** the file contains no float or double type and no model client reference, an AI actor requesting a calc run is refused (403), and a calc run cannot be created by a rule

### HCF-25-AC5: isolation and replay
- **Given** two restoration calls with the same operation id, and Nadia Cole of Bravo
- **When** both calls arrive, and Nadia reads the Alpha record's elapsed route
- **Then** one calc run exists, Nadia gets 404 with the same body; control: Dana (Alpha) reads it, 200

## Build notes (Run 13b R2)

Resolved in round R2 (commits 95521796 red-first tests, 8bdbb7ac code, and the R2 close commit with the QA-R2 defect fixes D1 to D7 and M260); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR2*Tests.cs, Tests.Structural/Run13bRoundR2Tests.cs and Tests.Unit ImpairmentElapsedMathTests. Forks F1525 to F1548 in the run status file.
