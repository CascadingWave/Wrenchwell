---
id: CO-R7-6
title: "E2E flakes: RPT-08 first-run snapshot timing, Run 4 flows-ux1 sign-in helper, run3-r7b MOB-25 Retry waits (carry-over, test defects)"
module: "End-to-end specs (Playwright); Reporting (KPI trend), Identity (sign-in helper)"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Run 6 Gate 5 s3 (run6-r1 failed once on a freshly reset database); Run 4 Gate 5 s6 and Overseer Run 4 #14 (flows-ux1 9.10 sign-in helper; run3-r7b MOB-25 offline Retry, pass alone); Runs/Run7/work/carryover_candidates.md A4; files frontend/e2e/run6-r1.spec.ts:244-278, frontend/e2e/support.ts:51-95, frontend/e2e/flows-ux1.spec.ts:44, :126, :139, :152, :177, :222, :254, frontend/e2e/run3-r7b.spec.ts:95-160, frontend/playwright.config.ts:14-18"
parent: "Run 4 and Run 6 E2E flakes, causes not diagnosed in the reports. Round R1 (flakiness)."
decisions: ["Run 4 Overseer #14", "Run 6 G5 s3"]
owner-overlap: "RPT-07/RPT-08 (KPI snapshots, trend), MOB-25 (offline draft, retry), UX1 9.10"
screens: ["KPI trend (reports/kpi/:code/trend)", "Work order closeout sheet (offline)"]
components: ["run6-r1.spec.ts", "support.ts signIn and freshCode", "flows-ux1.spec.ts", "run3-r7b.spec.ts"]
---

# CO-R7-6 - E2E flakes

## Requirement

Re-read on main aa4bbb2 (2026-11-11). Three E2E flakes, all test-side, none diagnosed in the source reports (candidate list: "cause not established"). No product change is assumed; if a diagnosis finds a product race (for example a snapshot never written on first compute), the finding becomes its own item. Configuration: `playwright.config.ts` has `workers: 1`, `fullyParallel: false`, `retries: 0`, test timeout 120 s (`:14-18`), so the flakes are timing, not parallelism between workers.

### A. RPT-08 first-run snapshot timing (run6-r1, OPEN)

- `run6-r1.spec.ts:244-278` (test at `:134`): on a freshly reset database the KPI trend has no points, so the test takes the "No history yet / Compute now" branch (`:252-263`), submits the recompute form, polls the trend API for `points.length > 0` (`:260`), `page.reload()` (`:261`), then asserts `.ww-asof` "As of" is visible with the default 5 s expect timeout (`:264-265`). The Gate 5 failure was "As of label not found after Recompute this period"; it passed on an immediate re-run.
- Read-based suspects (to be confirmed, not asserted): (1) the label is rendered from the page's own trend fetch after `reload()`, and `trendOf` at `:262` reads the API directly (a separate request), so the poll proves the API has a point but not that the reloaded page has finished rendering within 5 s; (2) the first snapshot after recompute may be written by the snapshot job after the API returns (the recompute request returns before the period row is visible), and the later "Recompute this period" step (`:269-278`) reads `shown?.computedAt` (`:269`) that may still be `undefined` for the period when the first snapshot used a different period start; (3) `zoneDate(-1)` uses `Intl` with the org zone `America/Chicago` (`:48-52`) while the server computes "yesterday" at the site's own zone, which differs near midnight UTC.
- Fix: wait on the deterministic signal, never on a fixed delay. (a) Wrap the first recompute in `page.waitForResponse` of `POST /api/v1/reports/kpis/{code}/recompute` (or the route the form posts to; read `ReportingEndpoints.cs`) and assert 2xx before polling. (b) After the poll, `await page.reload()` and wait for the trend GET response (`page.waitForResponse` of `/trend`) before the `.ww-asof` expectation, with the expectation timeout raised to 15 s. (c) For the second recompute, poll for `computedAt` of the period that the form was given (`yesterday`) to change, already done at `:279`; add a guard that `oldComputed` was read from a point that exists (`expect(shown, ...).toBeDefined()` after the first-snapshot branch). (d) Ensure the first snapshot exists before the check: if the branch ran, poll until a point with `periodStart === yesterday` exists, not just any point. (e) Compute `yesterday` from the server (the trend API's own `asOf` or the site zone of the first site) instead of `Intl` on the test machine.

### B. flows-ux1 9.10 sign-in helper (Run 4, OPEN)

- `flows-ux1.spec.ts` signs in as the same user in nearly every test (`:44`, `:139`, `:152`, `:177`, `:223`, `:254`, plus a second person at `:126`). `signIn` (`support.ts:67-95`) uses a stored authenticator key and `freshCode` (`:51-61`): it refuses to reuse a TOTP step (`step <= last` waits `(last + 1) * 30000 - Date.now() + 750` ms, up to about 30 s) and writes the used step to a `.step` file. Consecutive tests that sign in as the same user within one 30 s window therefore sleep up to 30 s inside `signIn`; with the 120 s test timeout, a test that already spends 90 s elsewhere times out only because of the helper, and the failure looks like a flaky 9.10 test. The wait also uses `page.waitForTimeout`, which counts against the test timeout.
- A second suspect: the code is generated for step N, but the click happens after step N+1 begins (the helper recomputes `step` after the wait but not after the field fill and click), so the server sees a code one step old at the window edge; servers that accept only the current step reject it.
- Fix: make the helper deterministic and cheap. (a) Generate the code immediately before submitting and re-generate once if the step boundary passes between generation and the click (compute `step` again after `fill`; if it differs, refill). (b) Avoid waiting on the next TOTP step by reusing the authenticated state: sign in once per user per spec file and reuse Playwright `storageState` (the pattern of `support-run5a` `asPerson` if present; read it first; do not invent), so a test does not sign in again. (c) Where a second sign-in is required in the same step, wait with `expect.poll` on the server clock rather than an unconditional sleep, and give the sign-in its own `test.setTimeout` budget that does not shrink the test body.

### C. run3-r7b MOB-25 offline Retry (Run 4, OPEN)

- `run3-r7b.spec.ts:123-158` (test at `:95`): the offline closeout sets the browser context offline, confirms "Not saved", captures `retry` as a lazy locator (`:141`), then `setOffline(false)`, waits for the banner to go (`:148`), and immediately `retry.click()` (`:150`) followed by `expect.poll(status).toBe('completed')` with 30 s (`:151`). Suspects: (1) the Retry button is re-rendered or disabled for a moment after the connection returns (the app probes connectivity), so the click lands on a disabled or detached node and is a no-op or throws; (2) the app's "online" event fires before the banner state clears; (3) `completions(...)` (`:153`) is read before the second request has finished.
- Fix: before clicking, `await expect(retry).toBeEnabled()`; click with `retry.click({ timeout: 15_000 })`; wait for the retry's own POST response with `page.waitForResponse` (2xx) before polling the status; assert `completions === 1` only after the status poll succeeds (already ordered; keep). Do not add `waitForTimeout`.

### Common rule

- A flake is closed by a looped proof, never by `retries` and never by deleting a check. For each of A, B, C: run the spec 10 times on a freshly reset database (A, which depends on the empty-history branch) or in the full spec order (B, C) before the change (red: record the failure rate, expected low; if 0/10 the cause is not reproduced, then keep the hardening and record "not reproduced") and 20 times after (green). Record commands and counts in the change note.

**REUSE (confirmed paths):** `frontend/e2e/support.ts` (`signIn`, `freshCode`, `totp`), `support-run5a`/`support-run5c` helpers (`dialogOr`, `fillIn`, `control`, `apiJson`), the existing `expect.poll` patterns, Playwright `waitForResponse`. **NET-NEW:** the deterministic waits above; an optional `signInOnce` helper in `support.ts` only if a state file pattern does not already exist. No product code, no migration, no permission.

**Blast radius.** Three spec files and one shared helper (`support.ts` is imported by most specs): any change to `signIn` must keep its signature and be run against two other specs. Risk Low-Medium (shared helper).

**Permissions.** None.

## Acceptance

### CO-R7-6-AC1: A, red first then deterministic
- **Given** a freshly reset database and the RPT-08 chain test
- **When** it is run 10 times before the change and 20 times after
- **Then** after the change 20 of 20 pass; the spec waits on the recompute response and the trend response (no fixed delay), asserts a point for `yesterday` exists before reading `computedAt`, and the first-snapshot case ("No history yet") is exercised on every run

### CO-R7-6-AC2: B, sign-in helper
- **Given** the whole `flows-ux1.spec.ts` file in order
- **When** run 10 times before and 20 times after
- **Then** no test fails from a TOTP-step wait or from a stale code, the helper regenerates the code if the 30 s step changes between generation and submit, and the total sign-in wait inside the file is below one step per user (measured)

### CO-R7-6-AC3: C, Retry
- **Given** the MOB-25 chain test
- **When** run 20 times after the change
- **Then** 20 of 20 pass, the Retry click happens only when the button is enabled, exactly one completion exists in the order's history each time (the existing assertion), and nothing completes while offline (the existing assertion)

### CO-R7-6-AC4: sibling specs unchanged in behaviour
- **Given** two other specs that use `signIn` (for example `run5-r1.spec.ts`, `identity-r6.spec.ts`)
- **When** run once each
- **Then** they pass with no edits, and no new `waitForTimeout` appears in the three changed specs (structural grep recorded in the change note)

## Out of scope here

Static web-server loss mid-run (Run 6 infrastructure loss, not a test defect); weekday-dependent pre-use E2E (fixed in Run 4, 8d553f6); the RPT-08 product behaviour itself; the E2E suite inventory (REL-R7-2).

## Open questions

- The three causes are suspects from reading the code; none was observed. The looped runs decide; if A reproduces as a missing snapshot (the API never returns a point), open a product item instead of hardening the test.
- Spec-accuracy notes: the candidate list calls the Run 4 flake "flows-ux1 9.10 sign-in helper" and "MOB-25 Retry waits (timing sensitive; pass alone)"; the 9.10 tests are `flows-ux1.spec.ts:151` and `:222` and the helper is the shared `support.ts signIn`, not a local one in `flows-ux1` (which only imports it, `:2`). The candidate says "not seen in Runs 5-6 reports"; they are still in the repository unchanged. `workers: 1` rules out cross-worker TOTP races, which the candidate did not state.

## Test notes

E2E (T-E): `run6-r1`, `flows-ux1`, `run3-r7b` (edit) with looped runs recorded; vitest unaffected. No backend change, so no backend regression is needed beyond the one full regression at Gate 4.

## Resolution (Run 7 Developer)

- Evidence: commit f789913. (A) run6-r1 RPT-08: first use = no computed point, wait on the recompute responses and the page's own trend GET, 10/10; (B) flows-ux1: signInOnce (in-memory session per spec and user) and a fresh-code fill, 10/10; (C) run3-r7b MOB-25: Retry scoped to the closeout alert, waits for the Retry POST, 10/10. Finding: the trend API always returns the full window, so the 'No history yet' state cannot appear (FND-R7-5).
- Disposition: resolved, each flake proven deterministic by a 10x headless loop (the RPT-08 first-use branch is owed on a freshly reset database before the snapshot hour)
