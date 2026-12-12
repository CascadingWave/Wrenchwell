# Wrenchwell 1.0: acceptance record (Run 17)

**Status:** written in Run 17 round R5, 2026-12-07, before Gate 4. The final full regression has not run.
**Sources:** `docs/requirements/run17-rounds.md` (the criteria), `docs/requirements/entries/FX17-*.md` (acceptance and resolution lines), `docs/requirements/run17-decision-register.md`, `Runs\Run17\work\dev_status.md` (suite counts and commits), `docs/release/security-review-1.0.md`, `docs/release/review-packets/README.md`.
**Base:** main a0c78fe7. Branch feature/20261206-wrenchwell-run17.

Status values:
- **met**: the evidence named shows it.
- **met-static-only**: shown by a source scan or a document check only; nothing ran it live.
- **carried**: not done in Run 17; the reason is given.
- **OWED**: still owed outside Run 17 (a ruling or an artefact from someone else); the owner is named.

Unless a row says otherwise, nothing below was exercised on a live stack after its fix. The requirement entries mark this as "resolved, not yet live-verified". Requirement status itself lives only in `docs/requirements`.

## Part A. The criteria of run17-rounds.md

### R1, workstream A (the table)

| Criterion | Evidence | Status |
|---|---|---|
| A1: each failing spec in known-issues.md passes alone and in any order (shuffled run) | F1916 (Run 9 root cause), F1920, F1921, F1922, F1928 (Run 9 chains alone on a fresh database: r2 4/4, r3 3/3, r4 3/3, r5 3/3, r7 3/3), F1929, F1933, F1935, F1936; shuffle 1 seed 20261207 80/94 files (14 traced), shuffle 2 seed 707 88/94 (6 traced and fixed, commit 61b98c9c). No fully green shuffle is recorded after the last fixes. E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min). | met in the E2E chain on the final head; a fully green shuffled run is not recorded |
| A2: one-time-code wait removed; register entry (RS identity); production config test proves the path is off | F1901; red b8a18897, code 2fcf0ee9; Run17RoundR1IdentityTests 1/1 (Production environment); Run17RoundR1Tests S1; desktop run 247 session reuses vs 28 code waits | met |
| A3: driver g17reg.ps1; dry-run output stored; negative test of the 5 s rule | logs\g17reg_dryrun.txt, logs\g17reg_selftest.txt (PASS / FAIL <5 s / FAIL exit=1); Run 16 failure reproduced (F1918) | met |
| A4: integration families longest-first, shared-code early; duration table in dev_status.md | Order Run17, Run16, Identity, Run4, then longest-first by the Run 16 durations (table in dev_status R1). Run 17 per-family durations come from the full regression of record (longest: Run12 2 h 37 m). | met |
| A5: date-dependent tests pinned; E2E desktop, phone, demo green on a fresh database (or each red ruled) | Dates: F1917, Run17RoundR1Tests S2 red 27 lines then green. E2E in R1: desktop 250 passed / 10 failed / 5 did not run / 1 skipped; phone 48/48; demo rerun 46 passed / 5 failed / 2 did not run. Failures traced and fixed later (F1922, F1928). E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min). | met |
| A6: seven efficiency measures recorded | Final values recorded at Gate 4/5 (FX17-9): (1) last product change 2026-12-07 12:45 (89e5c671) to a complete passing regression about 16.5 h with two E2E repairs (Run 16: 12.5 h); the 6 h target was NOT met; (2) 0 driver restarts; single-step reruns: integration core 2, E2E chain 3; (3) longest step Run12 integration 2 h 37 m (Run 16: 2 h 33 m), peak memory not recorded; (4) about 5 overseer memory pauses (about 1.5 h or more), one orchestrator wait loop reaped for low memory at about 05:25; (5) no product defect first found by the full regression (an E2E tooling artifact of the no-store header, a load hang in the import volume test, one flaky unit test); (6) fix rounds: R2 orchestrator items (9), R3-R5 items (10), final items (5), E2E tooling F1950 and F1951; 4 delta reviews on the final head; (7) usage not measurable from inside the sessions. | met (recorded); the 6 h target not met |

### R2, workstream B

| Criterion | Evidence | Status |
|---|---|---|
| OR63 and OR64 first | FX17-10, FX17-11; red 6d8511b0, code 84260f0c | met |
| OR53 all-sites cost helper | FX17-12; same commits; integration Run17 folder 40/40 | met |
| OR55 conservative ruling: cost at the shipped row | FX17-13; F1904 (RS) | met |
| OR56 data migration or definition version bump | FX17-14; F1905 (RS): code upgrade step drafts a version for approval | met |
| OR58, OR59, OR60/OR65, OR61, OR62, OR66 | FX17-15 to FX17-19; same commits; unit 21/21; frontend 15/15 | met |
| F1704 follow-on: move only if safe, else carry | FX17-20; F1906, F1912; guard-preserving command; M293; ensure_partitions 2/2 | met |
| FX16-19 stays accepted | No change made in Run 17 (no source shows one) | met |
| Run 4, 5, 8, 9, 12, 16 stock sibling suites | Run16 440/440; Run5 596/596; targeted classes 91/91 (Run6 KPI x4, Run9 ExactDecimalStock and R6PartCheck, Run12 R3KpiVersion and RFL2PeopleViaTeam, Run15 part x2, Identity, Audit partition). Full regression of record, package Stage 7 order (driver g17reg.ps1, tag f17, 2026-12-07 12:52 to 2026-12-08 00:49, at 89e5c671; backend, mobile and frontend/src unchanged since then up to 29e1e0af): Run4 896, Run8 420, Run9 1243, Run12 1280, Run16 440, Run5 596, all passed. | met |
| Orchestrator R2 review items R2F-1 to R2F-8 | Run17 folder 56/56; Run16 440/440; Run5 596/596; identity 34/34; F1930, F1931, F1932 | met; commit red-first cadc4d49, fix 214b99ee |
| R2F-9 | Cost-visibility gate follows the latest cut-over method; conservative | carried (dev_status: conservative, no change) |

### R3, workstream C

| Criterion | Evidence | Status |
|---|---|---|
| Close the Run 8 audit K8-85 gaps | Grounding at a0c78fe7: every code gap closed except MOB-13 and MOB-16 (both Should). Device-owed items listed in the adopter checklist. | met (code gaps); MOB-13, MOB-16 carried to 1.1 (F1913) |
| Server address configurable per install; no hard-coded localhost or project address; documented | FX17-21; red 493ea823, code 513416ae; docs/install/mobile-build.md section 2. The 127.0.0.1 fallback stays for development builds only (F1910). | met |
| Push requirements and what works without it | FX17-22; noProvider.r17 4/4; checklist lines 8 and 9 | met |
| App id stays com.wrenchwell.technician.dev | docs/install/mobile-build.md section 2 | met-static-only |
| Stepper requirement wording | FX17-23; Run17RoundR3Tests S3; 6/6 | met |
| Real-server failed-attempt check | FX17-24; WW_CONTRACT=1 against API 5472, fresh database, stack at 10ad8987: 9/9 | met |
| Demo release copy on a fresh seed (MR8-28) | Recorded by the Orchestrator from a fresh database at 29e1e0af: Runs\Run17\demo-output\Run17_Walkthrough_Full.mp4 (117 s, 2 MB, 12 narrated steps plus a 9-screen Run 17 tour, zero failed requests; the About release record is step 13) | met |
| Mobile npm advisories: Expo/jest upgrade if green, else carry | FX17-25; commit 10ad8987; lockfile update green; audit 26 -> 22 moderate; Expo/jest major upgrade carried (known-issues.md) | met (lockfile); carried (major upgrade: needs Expo SDK and jest majors) |
| New tests for each gap; full mobile jest green | jest 173 suites, 960 passed, 8 pending; tsc 0; gen-api check green (FX17-26, ca4d5c4b) | met |
| Human verification checklist for adopters | FX17-28; docs/install/mobile-verification-checklist.md; Run17RoundR3Tests S2 | met |
| Statement: verified by automated tests and simulators only | Checklist header; release notes section 6 | met |
| Mobile web target walked | R5 (F1944): `npx expo export --platform web` built (exit 0); walked live against the stack at 10ad8987 on dev_r9 as the seeded technician: sign-in screen, wrong password refused visibly, second factor, PIN setup, My day (server answer: nothing scheduled today, correct for 2 approved unscheduled orders), download complete (2 work orders, 340 assets, 3 lookups in the encrypted web store); 39 API calls, 0 failed; the walk revokes its own install. Served without a new port (Playwright answers the export from disk on a localhost origin, /api forwarded to 4471). | met (walk); the demo copy at Gate 5 stays with the orchestrator (MR8-28) |

### R4, workstreams D and E

| Criterion | Evidence | Status |
|---|---|---|
| D: complete security review in the ten named areas | Four C/S Engineer subagents; security-review-1.0.md | met |
| D: Confirmed High/Medium product defects fixed in this run | No High. Medium Confirmed: S17-1 fixed, S17-2 fixed (10fba22a). S17-5 (Medium, Confirmed) and S17-6 (Medium/Low, Confirmed) carried (F1940). | carried for S17-5 and S17-6: Orchestrator tier ruling Tier 2, carried to Scott as RS rulings (legal hold coverage per record; audit occurred_at from the database clock with a floor trigger); not fixed in 1.0 because both need a test-clock redesign or a per-record-type mapping with the database guard; recommended for 1.0.1 |
| D: lower findings | 12 more fixed in 10fba22a; S17-7 fixed in the R2 fix round; S17-9, S17-15, S17-17 carried (F1940); S17-21 fixed in R4 (licence register); S17-22 fixed at Gate 4 (G4-5) | met for the fixed; carried as listed |
| D: dependency scans with numbers; accepted-risk lines with expiry | Backend 68 projects 0 vulnerable; frontend 0; mobile --omit=dev 20 moderate, 0 high, 0 critical; no active exception line (FX17-25 removed four: cross-spawn and ws from Run 16, expiry 2027-03-31, and node-forge and terser added for S17-2) | met |
| D: SonarQube only if set up, else record not available | Not available; accepted by the Orchestrator | met |
| E: page load of main screens; API p50/p95 for work orders list, parts list, stock valuation, reports on a seeded database of recorded size | docs/release/performance-budgets.md: perf8 data volume recorded (5,000 assets, 25,000 parts, 2,000 work orders); 11 API calls p95 16 to 248 ms, all within budget; 10 screens ready p95 637 to 742 ms, 0 failed requests | met |
| E: slowest queries via EXPLAIN; clearly missing indexes or N+1 fixes | EXPLAIN ANALYZE of the slowest call (live stock value, 104.8 ms, index paths only); no index clearly missing, so none added; no N+1 seen | met (no change needed) |
| E: budgets in docs | docs/release/performance-budgets.md | met |

### R5, workstreams F and G

| Criterion | Evidence | Status |
|---|---|---|
| F: fold in real files from Runs\Run17\inputs; do not invent results | Inputs folder empty on 2026-12-07; no result folded in | met (nothing to fold in) |
| F: one review packet per reviewer, unverified items labelled | 10 packets, 87 items, every item UNVERIFIED with a blank result line (commit 79e75a10) | met |
| G: Wrenchwell_1.0_ReleaseNotes.md with the named sections | docs/release/Wrenchwell_1.0_ReleaseNotes.md (this run, R5) | met |
| G: Wrenchwell_1.0_Acceptance.md with each criterion and evidence | This file | met |

### Gate 4

| Criterion | Evidence | Status |
|---|---|---|
| C/S Engineer subagent over every area of the diff, fixes, self-close /code-review medium | Gate 4 Compliance/Security Engineer pass done, findings G4-1 to G4-6 and Stage 7 headers H1/H2 fixed (F1945); self-close review two rounds (F1947, F1948) | met |
| The ONE full regression on the committed head, Stage 7 order | Full regression of record, package Stage 7 order (driver g17reg.ps1, tag f17, 2026-12-07 12:52 to 2026-12-08 00:49, at 89e5c671; backend, mobile and frontend/src unchanged since then up to 29e1e0af): sync ok; build 0 errors; unit 3400/3400; structural all shards pass (Run17 round classes 8, 6, 2, 2, 2; A 497, B 286, C1 305, C2 324, C3 269, C4 155, D 821, E 55); integration Run17 113, Run16 440, Identity 116, Run4 896, Run12 1280, Run14 644, Run9 1243, Run15 587, Run3 1444, Run13 586, Run13b 428, Run7 444, Run6 523, Run8 420, Run5 596, Run2 208, Config 30, Operations 24, all passed; integration core 549/549 (first attempt aborted by the 2 min hang timeout on the 5000-row import volume test under parallel E2E load, 58 passed and 0 failed before the abort; passed alone with a 15 min hang timeout, and again 549/549 at 29e1e0af); frontend 2779 tests (one load-sensitive pre-existing flake, prj-r8 PRJ_LIST, carried in known-issues); ng build 580.21 kB; mobile jest 173 suites, 960 passed, 8 skipped, tsc ok, gen-api check ok; script harnesses 0 failing. The driver marks steps under 5 s FAIL even when their tests passed (rule too strict; carried). | met |
| E2E desktop, phone, demo on fresh databases on the final head | E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min). Run 16 for comparison: desktop 2.1 h with 17 failed, phone 27 min with 7 failed, demo 30 min with 7 failed. Two earlier attempts on 89e5c671 and c7eaccf0 failed on the no-store header observation artifact (F1950, F1951). | met |
| Orchestrator /code-review medium and /security-review on the same head; walkthrough and mp4; Gate 5 package; draft PR | Reviews headless from throwaway worktrees, one after the other: R2 (35ecf4ac), R3-R5 (1ed17eb5), final (3dc21ce2, base a0c78fe7; security COMPLETE, ten areas, no findings), final deltas (89e5c671, c7eaccf0, 29e1e0af). The security reviews found nothing at every head; code review findings disposed (fixes in F1946, F1949, F1950, F1951; test-tooling findings carried). Review cost about 13.5 USD in total. Walkthrough mp4 recorded (MR8-28 row). The Gate 5 package and the draft PR are the Orchestrator's, after this record. | met (reviews, walkthrough); Gate 5 package and draft PR follow |

## Part B. Acceptance criteria of each FX17 entry

| Criterion | Evidence | Status |
|---|---|---|
| FX17-1-AC1 dry run prints every step and its first command | logs\g17reg_dryrun.txt | met |
| FX17-1-AC2 5 s rule: PASS, FAIL (<5 s), FAIL (exit=1) | logs\g17reg_selftest.txt | met |
| FX17-1-AC3 root cause reproduced; one quoted argument string | logs\g17st_oldstyle.stderr.txt; F1918 | met |
| FX17-2-AC1 production proof: replayed code refused | Run17RoundR1IdentityTests 1/1 | met |
| FX17-2-AC2 no switch can skip the TOTP replay rule | Run17RoundR1Tests S1 (structural scan with planted controls) | met-static-only |
| FX17-2-AC3 storage states scrubbed and git-ignored | scrub-e2e-results-r17 red 2/3 fail at b8a18897, green 5/5 at 2fcf0ee9 | met |
| FX17-3-AC1 Press 4 found after more than 25 assets | F1916 (search= with pageSize 100); E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min) | met |
| FX17-3-AC2 every E2E query parameter bound by its handler | e2e-query-params-r17 red 3/1 at eec73dbb, green 4/4; 174 URLs, unresolved baseline 1 | met-static-only |
| FX17-4-AC1 a Run 12 file passes alone or shuffled on a fresh database | F1914, F1915, F1922; shuffles 1 and 2; E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min) | met in the chain on the final head; a fully green shuffled run is not recorded |
| FX17-4-AC2 no requireDemoChain call remains | Run17RoundR1Tests; Run16RoundR3Tests 17/17 | met-static-only |
| FX17-5-AC1 each formerly order-dependent spec passes after any other | Shuffles 1 and 2 (every red traced and fixed); E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min) | met in the chain order; "after any other" is shown by the two shuffles, not by a fully green shuffle |
| FX17-6-AC1 no literal 2026-2028 date without a reason | Run17RoundR1Tests S2 red 27 lines then green | met-static-only |
| FX17-7-AC1 failing file list empty or each ruled | Shuffle 1 80/94 (14 traced), shuffle 2 88/94 (6 traced and fixed); E2E chain alone on fresh databases at the final head 29e1e0af (2026-12-08 04:19 to 05:14): desktop 263 passed, 1 skipped, 0 failed (28 min); phone 48/48 (3.4 min); demo 54/54 (21 min): no failing file | met |
| FX17-8-AC1 integration steps follow the order | g17reg.ps1 dry run | met |
| FX17-9-AC1 the seven measures table current at each round end | dev_status table at R3 end; final values in row A6 above (Gate 4/5) | met (recorded); the 6 h target not met |
| FX17-10-AC1 diluted valuation: over threshold (90 > 50 USD) | Red 6d8511b0, code 84260f0c; integration Run17 folder 40/40 | met |
| FX17-10-AC2 all unpriced: value rule at the average | Same | met |
| FX17-10-AC3 control, cross-org 404, replay one effect | Same | met |
| FX17-11-AC1 receipt reversal restores uncovered | Same | met |
| FX17-11-AC2 scrap-mode return nets to zero | Same | met |
| FX17-11-AC3 cross-org 404, replay one reversal row | Same | met |
| FX17-12-AC1 one-site holder sees null FIFO costs | Same | met |
| FX17-12-AC2 all-sites holder and average method unchanged | Same | met |
| FX17-13-AC1 lost units from the shipped-cost layer (2.00, not 3.00) | Same | met |
| FX17-13-AC2 cross-org 404, replay one transfer_in row | Same (the entry's Given/When/Then text is malformed: "Then undefined") | met |
| FX17-14-AC1 upgrade corrects the note and drafts one unapproved version | Same | met |
| FX17-14-AC2 idempotent; nothing for a corrected org | Same; R2F-5 (skip on a validation error) green in the fix round | met |
| FX17-15-AC1 earlier cut-over consumption not listed | Same; R2F-2 narrowed by F1931 | met |
| FX17-16-AC1 same shortfall price in one post or two (10.00) | Unit Run17RoundR2 + Run16FifoMathTests 21/21 | met |
| FX17-17-AC1 no link: transfer_in costs 2.00 | Integration Run17 folder; R2F-4 green in the fix round | met |
| FX17-18-AC1 two grants: two warning rows, one warning | Integration Run17 folder | met |
| FX17-18-AC2 no qualifications.view: no code, no expiry, audit row written | Same; R2F-3 and R2F-6 (F1932) | met |
| FX17-18-AC3 cross-org 404, replay one membership | Same (the entry's text is malformed: "Then undefined") | met |
| FX17-19-AC1 re-draft keeps costingMethod fifo | Frontend 15/15 (R2) | met |
| FX17-19-AC2 history 503 shows in the history section with retry | Frontend 15/15 (R2) | met |
| FX17-20-AC1 one month moved: rows unchanged, chain intact, guards identical | Integration Run17 folder; repartition 8/8 red then green; R2F-1 chain verify (F1930) | met |
| FX17-20-AC2 gap, overlap or empty default refused, nothing changed | Same | met |
| FX17-20-AC3 ensure_partitions: no 42P17, next month created | ensure_partitions 2/2; M293 | met |
| FX17-21-AC1 release build without address: message, nothing sent, not localhost | Red 493ea823 (4 F / 5 P), code 513416ae; jest serverAddress.r17 green | met (jest only; device owed) |
| FX17-21-AC2 dev fallback works; release https base works | Same | met (jest only; device owed) |
| FX17-22-AC1 no provider: no permission, no token, no request | noProvider.r17 4/4 | met (jest only; device owed) |
| FX17-23-AC1 AC4 names the stepper | Run17RoundR3Tests S3 (6/6); 513416ae | met-static-only |
| FX17-24-AC1 failed_attempt semantic holds against a real server | contract.real.test.ts 9/9 with WW_CONTRACT=1 (r3_contract.json) | met |
| FX17-25-AC1 npm ci, tsc, gen-api check, jest green, or carried | 10ad8987; jest 173 suites 960 passed 8 pending; major upgrade carried | met (lockfile); carried (Expo/jest major) |
| FX17-26-AC1 gen-api:check passes | ca4d5c4b; tsc 0; jest 960 passed | met |
| FX17-27-AC1 Run17RoundR3Tests S1 holds (owed line present while no root LICENSE) | 513416ae; Run17RoundR3Tests 6/6; F1924, F1925 | met-static-only |
| FX17-28-AC1 every area and the statement present | Run17RoundR3Tests S2; docs/install/mobile-verification-checklist.md | met-static-only |
| FX17-29-AC1 MOB-13 and MOB-16 in the 1.1 list of the 1.0 release notes | docs/release/Wrenchwell_1.0_ReleaseNotes.md section 2 | met |

## Part C. Other Run 17 items with acceptance

| Criterion | Evidence | Status |
|---|---|---|
| F1934: recipients beyond the 50th person can be chosen on the schedule, KPI alert and executive summary forms | schedules-r17r4.spec.ts, alerts-r17r4.spec.ts, exec-summary-r17r4.spec.ts; frontend 46/46 (R4) | met |
| F1923: the Add permit dialog duration marker follows the template version | R2 frontend red (F1923 + OR66 7 F / 4 P), then green (frontend 4/4 + 11/11) | met |
| Root LICENSE for the FSL | Owed by CascadingWave (F1924): the FSL variant, the licensor name and the verbatim text are CascadingWave's to supply | OWED (CascadingWave) |

## Part D. Run 18: the 1.0 install kit (dry run only)

Criteria: docs/requirements/run18-rounds.md; entries docs/requirements/entries/FX18-1..30; forks docs/requirements/run18-decision-register.md (F1952 and up). "met" here means met by the evidence named; nothing was deployed to a cloud (live-proof owed, docs/install/kit-verification.md).

| Row | Item | Evidence | Status |
|---|---|---|---|
| A1-A3 (FX18-1..7) | no per-server state; two API hosts on one database | docs/install/scaling.md audit table; Run18RoundR1IntakeQrTests, Run18RoundR1IntakeQrIsolationTests, Run18RoundR1PerCopyStateTests (red then green) | met |
| B1-B4 (FX18-8..12) | bootstrap without superuser, verify, restricted-admin test, TLS settings, guide | Run18RoundR1BootstrapTests, Run18RoundR1UnitTests, Run18RoundR1Tests; docs/install/database-bootstrap.md | met (managed service itself: live-proof owed) |
| C1-C7 (FX18-13..20) | storage providers, backups, isolation, About line, guide | Run18RoundR2UnitTests, Run18RoundR2ProviderTests, Run18RoundR2StorageMaintenanceTests, Run18RoundR2IsolationTests, Run18RoundR2AboutTests, about-storage-r18.spec.ts, run18-r2-storage.spec.ts; docs/install/storage.md | met (real account and bucket: live-proof owed) |
| D (FX18-21..26) | Azure kit, scripts, guide, verification, client address, edge mode | Run18RoundR3KitTests, azure-kit-r18.test.mjs, Run18RoundR3ForwardedTests; bicep build/lint, PSScriptAnalyzer, shellcheck, caddy validate (kit-verification.md A1-A14) | met-static-only (deployment: live-proof owed) |
| E (FX18-27..30) | AWS kit, scripts, guide, verification | Run18RoundR4KitTests, aws-kit-r18.test.mjs; terraform fmt/validate, tflint (kit-verification.md W1-W12) | met-static-only (deployment: live-proof owed) |
| F (FX18-31..33) | E1d record, scaling guide, mobile build guide | docs/install/managed-postgres-versions.md, scaling.md, mobile-build-guide.md; Run18RoundR5DocsTests | met (documentation read on 2026-12-08, not verified by deployment) |
| G (FX18-34) | release notes addendum, known issues, this part, kit-verification complete, install README | Run18RoundR5DocsTests | met |
| OWED | root LICENSE; pack/FIFO scope ruling | release notes section 9 and 10, known issues | OWED (CascadingWave; Scott and the Orchestrator) |
| Gate 4 | security review, code review, one full regression on the PR head | (filled at Gate 4) | pending |
