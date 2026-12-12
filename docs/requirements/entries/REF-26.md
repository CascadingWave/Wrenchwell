---
id: REF-26
title: "Shipped test set for the arithmetic, run on every build and by the customer"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-26 (AIF-05; PR03 4.4); grounding G2 (REF-26); Addendum RR10"
tag: PARTIAL
decisions: ["RR10", "RR7", "RR9", "RR4"]
owner-overlap: "REF-18 to REF-21 (R2: the classes under test), REF-25 (shadow vectors), REF-31 (date cases), REF-66 (R6: packet may list the self-test), Run 9 golden vectors (CalculationGoldenVectorTests)"
screens: ["Calculations admin (self-test panel)"]
components: ["Vectors/*.json embedded resources", "CalculationGoldenVectorTests", "SelfTestService", "POST /calculations/self-test", "app.calc_selftest_run"]
---

# REF-26 - Shipped test set for the arithmetic

## Requirement

The pack ships a set of worked cases for both methods (including: first use after Jan 1, 2026; exactly equal to the threshold; 364, 365 and 366 days; same-day events; blank full charge; revised charge; follow-up-test window; each category threshold). The set runs on every build and the customer can run it on its own installation. A practitioner reviews the cases before release; until then they are labeled draft. The build fails when any case fails; the customer-run result is saved with the version.

Priority (F5 file): Must (Pack-1)

Source (F5 file): AIF-05; PR03 4.4; SME:CL, AR, PN

Open question (F5 file): Practitioner review of cases (Q11)

## Grounding

Tag: PARTIAL. The build-time harness is built; the customer-run path is new.

- Golden vector Theory: every case of `Tests.Unit/Run9/Data/calc_<name>_v<n>.json` runs on every build (`CalculationGoldenVectorTests.cs:16-18,58-66`; unit step in `scripts/ci/steps.txt`). Case = id, inputs, parameters, priors, expected results or expected error. Vectors are pure (`Calculate` over `CalcArgs`, no DB).
- The `Shipped` array of classes is hard-coded (`:18`): a new calculation needs an entry and a data file or it is untested (F5-REF-26-3).
- F5-REF-26-1: vectors live under `backend/tests`, not in a shipped assembly. RR10: embed them in `Wrenchwell.Modules.Calculations` as resources, so build and customer run the same bytes.
- Replay of stored runs exists (`POST /calculations/runs/{id}/replay`, `CalculationEndpoints.cs:52`) but is per run, not a set.

## Design

- Vector files (data): `leak_rate_annualized_v1`, `leak_rate_rolling_v1`, both `_shadow_v1`, `clock_dates_v1`. Top-level `status: "draft"` until a practitioner review is recorded in a later content version (`reviewedBy`); the label "draft, cases await practitioner review" is shown wherever results are shown.
- Cases (minimum): first use after the effective date (365 days basis); equal to threshold (cross-multiplication, `10.00` not exceeds); one ulp over; 20.004 at scale 2 and limit 20 (exact exceeds); 364, 365, 366 days; same day (needs review); blank full charge (unknown); revised charge (two runs, two charges); follow-up window override; each category threshold with its own parameter set; exempt reason (not required); the F5 worked values 91.25 and 10.00 percent; clock date cases of REF-31 and REF-35 against shipped content values. Values are test data, not product numbers; no source text.
- Build: `GoldenVectorTests` reads the embedded set; any failing case fails the build; planted-failing-case control.
- Customer: `POST /calculations/self-test` (person, `calculations.administer`, `X-Client-Operation-Id`) runs every registered calculation against its shipped vectors with no database reads of tenant calculation data, writes one `calc_selftest_run` row (engine version, vector set version and hash, counts, per-case results, result hash, pack content version) and one audit row in one transaction. A vector set whose hash differs from the embedded hash is reported `failed` with reason `vector_set_changed`.
- Reads: `GET /calculations/self-test/runs` and `/{id}` (`calculations.administer`). Table `app.calc_selftest_run` as spec 2.6 (append-only, FORCE RLS, no DELETE).
- Audit: `calculations.selftest.completed`, `calculations.selftest.refused`. Float scan covers the new classes (directory scan, planted control).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Refrigerant coordinator [SME]: the worked cases are the thing I will actually review; I need the inputs, the arithmetic and the expected number on one page [INF].
- Priya (admin lens) [SME]: I want a button that says the arithmetic on this installation matches the shipped cases, with a date [INF].
- Colette (counsel lens) [SME]: "draft" must stay visible until a named reviewer is recorded [INF, U].

## Acceptance

### REF-26-AC1: the build fails when any case fails (source acceptance)
- **Given** the embedded vector set with all cases passing
- **When** a case is edited to expect 10.01 where the code returns 10.00, and the unit step runs
- **Then** the Theory fails and names the case id; restoring the case passes (planted-failure control)

### REF-26-AC2: the customer runs the set and the result is saved with the version (source acceptance)
- **Given** Dana Whitfield with `calculations.administer` in Alpha
- **When** she calls `POST /calculations/self-test` with operation id `op-1`
- **Then** the response lists every case with pass or fail, counts, the vector set version and hash and the label "draft"; one `calc_selftest_run` row stores them with `ran_at` from the database clock; audit `calculations.selftest.completed` is written in the same transaction

### REF-26-AC3: required cases are present
- **Given** the shipped set
- **When** the structural test enumerates case ids
- **Then** it finds first use, exactly equal, one over, 364, 365, 366 days, same day, blank full charge, revised charge, follow-up window, each category threshold, 20.004 at limit 20, 91.25 and 10.00 percent, and the REF-31 date cases; a missing family fails the test

### REF-26-AC4: a changed vector set is reported, not trusted
- **Given** an installed copy whose vector resource was altered
- **When** the self-test runs
- **Then** the row is `failed` with reason `vector_set_changed` and the audit row carries both hashes

### REF-26-AC5: permission, actor and cross-organization (negative)
- **Given** Luis Ortega (technician, `calculations.create` only), a rule, an AI session and a Bravo administrator
- **When** each calls `POST /calculations/self-test` or reads Alpha's runs
- **Then** Luis gets 403, the rule and AI get 403 `calculation_actor_not_allowed` with `calculations.selftest.refused`, Bravo's list is empty and `GET /calculations/self-test/runs/{alpha id}` is 404; Dana gets 200 (NC1, NC2)

### REF-26-AC6: replay and concurrency
- **Given** the same operation id sent twice and two administrators starting runs at the same moment
- **When** the requests complete
- **Then** the replay returns the first row and writes one row; the concurrent runs write two rows with their own ids and hashes; no row can be updated or deleted (UPDATE and DELETE refused)

## Deferred

Practitioner review and the removal of the draft label (a content version after review, Q11). Listing the self-test in the appliance packet is REF-66 (R6).
