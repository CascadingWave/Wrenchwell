---
id: CO-R7-5
title: "R1aIsolationTests clock-template case: remove hard-coded dates and random history timestamps, order independent (carry-over, test defect)"
module: "Scheduling (deadline clocks, M046); test suite"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Run 5 Gate 5 s6 ('order-dependent date constraint, fails alone'); Runs/Run6/work/dev_status.md lines 113, 131, 219, 388 (the failing case is named at 388); Runs/Run7/work/carryover_candidates.md A4; test backend/tests/Wrenchwell.Tests.Integration/Run4/R1aIsolationTests.cs:136, :138, :185, :241, :279-298, :479, :522, :682, :693, :760"
parent: "Known failing case, 895/896 in every Run 5 and Run 6 full regression. Round R1 (flakiness)."
decisions: ["Addendum D4, D20, D24, D25 (M046 clocks)"]
owner-overlap: "M046 clock tables isolation tests; Run 4 R1a"
screens: []
components: ["R1aIsolationTests", "InsertVersion / InsertDeadline / InsertExtension / InsertCorrection SQL constants", "SeedAsync (committed shared data)", "TestDatabase.RunAsync"]
---

# CO-R7-5 - R1aIsolationTests clock-template case

## Requirement

Re-read on main aa4bbb2 (2026-11-11). The failing case is named in Run 6 dev_status line 388: `R1aIsolationTests.GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem` (`R1aIsolationTests.cs:236-253`). The candidate list says "the exact failing assertion was not captured". By reading the file it can be reconstructed; the cause below is a read-based diagnosis and must be CONFIRMED red-first (run the two tests in the stated order) before the fix.

### Defect (OPEN, test defect; no product change)

- `GivenContextA_WhenUpdatingOrgBRows...` closes B's open clock-template version with a hard-coded date: `const string VersionClose = "UPDATE app.clock_template_version SET effective_to = DATE '2026-12-31', ... WHERE org_id = @t AND effective_to IS NULL"` (`:241`) and asserts the negative control "B reaches its open version" (`:248`).
- `ck_clock_template_version_effective` (`M046_...sql:281`) requires `effective_to >= effective_from`. A DIFFERENT test in the same class, `GivenEfScope_WhenReadingAndWritingM046Rows_ThenTheyRoundTrip_AndScopeAIsBlind` (`:740-800`), COMMITS (via `fx.RunAsync`) an open version of organization B with `EffectiveFrom = new DateOnly(2027, 1, 1)` (`:757-761`; the `:760` history row is `UtcNow.AddYears(10)`). When that test has run first (xUnit orders tests within a class non-deterministically), the `UPDATE ... WHERE effective_to IS NULL` of `:241` also hits that 2027-01-01 version and writes `2026-12-31 < 2027-01-01`: the check constraint fails and the test throws. Run alone it passes; that is the "order-dependent date constraint" of Run 5. It is also date-dependent in the sense that every hard-coded 2026/2027 literal in the class (`:50`, `:56`, `:63`, `:69`, `:241`, `:279-298`, `:479`, `:552`, `:682`, `:693`, `:757-760`) assumes the calendar of the run it was written in.
- Further hard-coded or random timestamps (not shown to fail, same cause class): `:136` `HistoryArgs` uses `DateTimeOffset.UtcNow.AddSeconds(Random.Shared.Next(1, 100_000_000))` (random effective-from within about 3.2 years; the unique `(org, site, effective_from)` key makes a collision possible, about 10^-8 per pair, and the value is not reproducible); `:138` `Due = 2026-12-05`; `:185`, `:279-281`, `:298` `new DateOnly(2026, 6, 30)` as `effective_to` against `effective_from DATE '2026-01-01'` (`:50`); `:522` `UtcNow.AddYears(5)`; `:693` `new DateOnly(2031, 7, 1 + Random.Shared.Next(0, 28))`.

### Fix (test only)

- Compute every date from one fixed fixture anchor owned by the test class (a `static readonly DateOnly Anchor = new(2030, 1, 1)` or `DateOnly.FromDateTime(<injected clock>.UtcDateTime)` where the row meaning is "relative to now"), with all other dates expressed as `Anchor.AddDays(n)`; no `Random` in any value that reaches the database (`Random.Shared` stays only where the value is a non-semantic uniqueness suffix such as `Code()` which already uses a Guid). A fixed anchor is preferred over `DateTime.UtcNow` so that rows are reproducible and the unique keys do not depend on the date.
- `VersionClose` must close with a date that satisfies the constraint for every open version in the organization regardless of which tests committed first: `SET effective_to = effective_from + 1000`-style relative SQL (for example `effective_to = effective_from`, which satisfies `>=` for any row), and the assertions that depend on the literal (`:479` `effective_to` once-set check; `:482` the later `2027-01-31` re-set must still be a different date from the first: use `effective_from + 30` and `+ 60`).
- Order independence: tests that commit shared state to the long-lived organizations in `Orgs`/`Seeds` (`:94-98`, `SeedAsync`) must not leave data that changes another test's `WHERE effective_to IS NULL` result. Either give the EF round-trip test its own template (it does: `template = Guid.CreateVersion7()`, so the version is on a different template; the UPDATE in `:241` is org-wide, not template-wide, so scope it: `AND template_id = @tpl` with the seeded template of the test) or run the committing test against a fresh organization. Prefer scoping the UPDATE to the seeded template; it keeps the isolation intent (A's context touches 0 of B's rows, `:245-247`) because the org filter `org_id = @t` stays.
- Prove deterministic: run the class in 20 random orders (xUnit `-parallel none` with a seed, or a runner loop with `--filter` permutations of the two tests: EF round-trip first, then the update test; then reverse), and run the update test alone; all pass. Record the commands in the change note.

**REUSE (confirmed paths):** `R1aIsolationTests` helpers (`OrderArgs`, `VersionArgs`, `HistoryArgs`, `SeedAsync`, `Isolated`), `TestDatabase.AsAppAsync`/`RunAsync`, the injected-clock pattern used by other Run 6 tests. **NET-NEW:** the anchor constant, relative-date SQL, template-scoped UPDATE. No product change, no migration, no permission.

**Blast radius.** One test class (19 tests); the five M046 tables are read-only evidence. Risk Low; the danger is loosening an assertion, which the acceptance criteria forbid.

**Permissions.** None.

## Acceptance

### CO-R7-5-AC1: red first, the order dependency is reproduced on main
- **Given** the unchanged class
- **When** `GivenEfScope_WhenReadingAndWritingM046Rows_ThenTheyRoundTrip_AndScopeAIsBlind` runs first and `GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem` second, against one database
- **Then** the second fails with `ck_clock_template_version_effective` (23514); run alone it passes (this reproduces the known case and confirms the diagnosis; if it does not, the developer records the real failing assertion and corrects the diagnosis here)

### CO-R7-5-AC2: no hard-coded calendar dates and no random timestamps
- **Given** the fixed class
- **When** a structural scan of `R1aIsolationTests.cs` (comments stripped) runs
- **Then** it finds no `DATE '20` literal, no `new DateOnly(20` literal other than the anchor declaration, no `Random.Shared` in a date or timestamp value, and no `UtcNow.Add...` that reaches an INSERT without going through the anchor

### CO-R7-5-AC3: order independent
- **Given** the class run in the order (EF round-trip, update test), the reverse order, and with each test alone
- **When** run
- **Then** 19 of 19 pass in every order, repeated 20 times

### CO-R7-5-AC4: no assertion is weakened
- **Given** the isolation assertions (zero rows for A on B's rows, negative controls for B, WW001 for the frozen version, `uq_site_timezone_history_from` duplicate refused)
- **When** the diff is reviewed
- **Then** every original `Assert` is present with the same expected value or a relative equivalent; the duplicate-key test still uses one fixed instant

## Out of scope here

The M046 migration and the clock tables; other date-dependent tests (a repository-wide grep for `DATE '2026` is a REL-R7-2 sweep item); E2E weekday-dependent specs.

## Open questions

- Spec-accuracy notes: the candidate list cites `R1aIsolationTests.cs:138 Due = 2026-12-05` and `:185 effective_to 2026-06-30` and `:136` random history; all confirmed at those lines on main. The candidate says the failing assertion "was not captured"; dev_status line 388 names the test (`GivenContextA_WhenUpdatingOrgBRows_ThenZeroRows_AndContextBReachesThem`), and the cause above is inferred from the code, not observed: AC1 is the proof step.
- The Run 5 report says the case "fails alone"; the candidate list repeats it. My read of the code says the update test passes alone and fails only after the EF round-trip test has committed its 2027-01-01 version. If it also fails alone, the cause is another hard-coded date and AC1 must record which assertion. `TestDatabase.RunAsync` (`Infrastructure/TestDatabase.cs:173`) is the committed-scope helper (used for seeds), which the diagnosis relies on; the developer confirms that it commits.
- Note `Due = 2026-12-05` is only used as stored data and is not compared with today; it is replaced for hygiene, not because it fails now.

## Test notes

integration (T-I): `Run4/R1aIsolationTests` (edit); AC2 structural scan can be a small structural test or a one-time grep recorded in the change note. Run the whole Run 4 folder after the edit; the rest of the suite must stay green (the known 895/896 should become 896/896).

## Resolution (Run 7 Developer)

- Evidence: commit f41d5fa. Run7 R1aIsolationOrderTests (20 seeded orders, EF-first order red before the fix) and Run4 R1aIsolationTests fixed (template-scoped VersionClose, clock-relative dates).
- Disposition: resolved, verified by the targeted integration suites (not yet live-verified on a running stack; the Gate 4 full regression is owed)
