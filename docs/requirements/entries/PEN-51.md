---
id: PEN-51
title: "Server clock health"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R7"
status: Resolved
source: "Module K PEN-51 (Should, Run 2); CG-42; F3 CG13, F5 CG15; REC-42; REF-37 (see SAF-51a); grounding K6 section PEN-51"
tag: PARTIAL
decisions: ["Addendum D23", "Addendum D28", "Addendum D30", "DE4"]
owner-overlap: "PLT-05 About, PLT-06 job monitor, PEN-50 install self-check (reads the latest clock check), DE4 server time of record, NoEgressTests"
screens: ["frontend about (features/notifications/about.ts)"]
components: []
---

# PEN-51 - Server clock health

## Requirement

Full source text: "**Server clock health.** The platform checks the server clock against a time source, alerts an admin on drift beyond an admin-set limit, and records the check. Time of record stays the server time (DE4)". Priority Should (Run 2). Source rows CG-42; F3 CG13, F5 CG15; REC-42; REF-37. Decision: none.

## Grounding

Tag: PARTIAL. REUSE: the install-time check in `preflight.sh`, `IClock`, the Worker per-organization job loop, notification types as seed rows, rule values. NET-NEW: runtime check, stored result, admin-set limit, alert, optional provider interface.

- `scripts/ops/preflight.sh:196-215` compares host NTP sync, Docker clock and database clock (`SELECT extract(epoch FROM now())`); it is an installer script, not the product.
- `SharedKernel/Core.cs:19-24` `IClock { UtcNow }` with `SystemClock`; `RecordedAt` is "the server clock (database default, never edited)" (for example `ExecutionData.cs:12`, `Closeout.cs:62`); signature `signed_at DEFAULT now()` and `client_time` (M038:57,64).
- Worker: `Wrenchwell.Worker/Program.cs` `JobLoop` (30 s default), `OrganizationJobs.RunCycleAsync` (l.31-100) runs only per-organization jobs; there is no host-level job slot. `JobMonitor.cs` (PLT-06).
- Not found by `clock_health`, `ClockHealth`, `drift`, `time_source` in backend/src; `ntp` appears only in preflight and docs.
- No egress is allowed (`NoEgressTests`, `scripts/ops/egress-allowlist.txt`).

SAF findings for this row:
- SAF-51a: the K row cites `REF-37` as a source, but REF-37 is "Overdue and warning behavior" (F5 line 149), not clock health. The origins are `REC-42` (F3 line 165, Could, Pack-2) and F5 CG15; K rates PEN-51 Should while REC-42 is Could (priority mismatch recorded; kept Should as K states).
- SAF-51b: K says "extends PLT-05/PLT-06"; F5 CG15 says "PLT-05 or PLT-06", not settled. This row puts the result on About (PLT-05) and the self-check; PLT-06 is unchanged.
- SAF-51c: the product cannot reach a time source by default (release notes: only the mail server and the sign-in provider). A query to an administrator-named server would be a new egress. Ruling D23: compare the application host clock with the database clock, plus an optional provider interface with a fake; no egress is added and no real network provider is shipped.
- SAF-51d: DE4 says server time is of record; the code has two server clocks (the database `now()` default and the host `IClock`). The runtime check compares them. Time of record stays the database clock; this row never changes it.

## Design

- Interface `ITimeSourceProvider` (in `Wrenchwell.Modules.Platform.Contracts`): `Name`, `Task<TimeSourceReading> ReadAsync(ct)` returning `UtcInstant` and `RoundTripMs`. Shipped implementations: `NullTimeSourceProvider` (`not_configured`) and `FakeTimeSourceProvider` (offset set by configuration `Clock:Fake:OffsetMs`, used by tests and local). No implementation opens a socket or HTTP connection; a structural test (pattern of `NoEgressTests`) fails if the clock module references `HttpClient`, `Socket` or `NtpClient`. A licensee that registers a provider reading local host sync state is outside this row; any network provider needs its own egress-allowlist ruling.
- Table `app.clock_check` (new migration, number assigned at build; `M080` recipe: composite PK, UUIDv7, FORCE RLS, no DELETE grant, `tg_reject_delete`, `tg_immutable_keys`): `checked_at`, `host_clock_at`, `db_clock_at`, `host_offset_ms` (host minus database, round trip halved), `round_trip_ms`, `provider_name`, `provider_offset_ms`, `tolerance_ms`, `outcome` (`ok`, `drift`, `provider_unavailable`), `check_basis` (`database`, `database_and_provider`), `episode_id` (groups consecutive drift checks), `notified` (boolean).
- Settings are rule values (rule set `platform.clock`, admin-overridable like `reporting.export`): `clock.tolerance_seconds` (default 5, allowed 1 to 3600), `clock.check_interval_minutes` (default 60, allowed 15 to 1440), `clock.provider` (default `none`; names of registered providers only).
- Worker job `ClockHealthJobs` (static class in `Wrenchwell.Hosting`, one line in `OrganizationJobs.RunCycleAsync`): per organization, runs when the last check is older than the interval; reads the database clock with `clock_timestamp()` and the host clock around one round trip; reads the provider when set; stores a row; a drift episode starts on the first `drift` row (`platform.clock_check.drift_detected`, one notification) and ends on the first `ok` row after it (`platform.clock_check.recovered`); further drift rows in the episode add rows but no new event or notification. A provider failure stores `provider_unavailable`, raises no drift alert and is shown on About.
- Alert: one new notification type seed row `clock_drift` to administrators (existing `NotificationJobs`, in-app and the organization's configured channels).
- API: `GET /api/v1/platform/clock-health` (`configuration.view`: latest result, open episode, last 50 checks); `POST /api/v1/platform/clock-health/check` (`configuration.administer`, run now, 1 per minute); `PUT /api/v1/platform/clock-health/settings` (`configuration.administer`, writes the three rule values through the existing rule value service, which writes the existing rule-value change audit row). Error codes: `422 clock_tolerance_invalid`, `422 clock_interval_invalid`, `422 clock_provider_unknown`.
- Screen: a "Server clock" card on the existing About page for `configuration.view` (status, last check, drift limit, provider name; a banner while an episode is open). Strings in a lazy file.
- Audit (same transaction as the row, constants in `PlatformEvents`, catalog rows with the token `clock_check`): `platform.clock_check.drift_detected`, `platform.clock_check.recovered`.
- Retention: record type `clock_check` (event `created`, `purge: false`); at 60 minute default about 8,800 rows per organization per year, accepted [INF]; the interval floor of 15 minutes bounds growth. RS: audit and retention.
- Time of record: unchanged. No code path reads `clock_check` to adjust any stored time.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair (AI lens) [SME]: two clocks that disagree by seconds make audit trails read out of order; the check should say which clocks and how far apart, and alert once per episode, not every hour [INF].
- Colette Landry (AI lens) [SME]: refrigerant leak and inspection dates are dated by site-local day; drift of seconds rarely matters, drift of minutes near midnight does [INF].

## Acceptance

### PEN-51-AC1: Within tolerance is recorded as ok

- **Given** the tolerance is 5 seconds, the database clock reads 2027-03-15T14:00:00.000Z and the host clock reads 14:00:02.000Z, and no provider is set
- **When** the clock check job runs
- **Then** a row with `host_offset_ms` about 2000, `tolerance_ms` 5000, outcome `ok`, `check_basis` `database` is stored, no notification is sent and no audit event is written

### PEN-51-AC2: Drift beyond the limit alerts once per episode

- **Given** the same setting and a host clock 9 seconds ahead at 2027-03-15T15:00:00Z
- **When** the job runs at 15:00, again at 16:00 (still 9 seconds ahead) and at 17:00 (offset 1 second)
- **Then** the 15:00 row is `drift`, one `clock_drift` notification is sent to each administrator and `platform.clock_check.drift_detected` is written in the same transaction as the row; the 16:00 row is `drift` with the same `episode_id` and no new notification or event; the 17:00 row is `ok` and `platform.clock_check.recovered` is written

### PEN-51-AC3: Optional provider with the fake; failure is not drift; no egress

- **Given** `clock.provider` is the fake with offset +12000 ms and the host and database clocks agree
- **When** the job runs, and then the fake is made to throw
- **Then** the first row has outcome `drift`, `check_basis` `database_and_provider` and `provider_offset_ms` 12000; the second has outcome `provider_unavailable`, no drift alert, and About shows "time source not reachable"; the egress scan and the structural no-socket test for the clock code both pass

### PEN-51-AC4: Settings validated (negative)

- **Given** an administrator with `configuration.administer`
- **When** they set `clock.tolerance_seconds` to 0, `clock.check_interval_minutes` to 5, and `clock.provider` to `pool.ntp.example`
- **Then** the answers are `422 clock_tolerance_invalid`, `422 clock_interval_invalid` and `422 clock_provider_unknown`, nothing changes, and a user with only `configuration.view` gets 403 on the PUT

### PEN-51-AC5: Tenant isolation

- **Given** organization A with an open drift episode and organization B with none
- **When** a B administrator opens About and calls `GET /platform/clock-health`, and requests A's check id
- **Then** B sees only B's checks, no banner, and A's id answers 404 `not_found`; A's administrators see A's episode (negative control)

### PEN-51-AC6: Time of record is not changed

- **Given** a drift episode is open (host 9 seconds ahead)
- **When** a user signs a record at database time 2027-03-15T15:10:00Z
- **Then** `signed_at` and every `RecordedAt` equal the database default, not the host clock, and the check did not alter any stored time

## Deferred

A real network time provider is not built (SAF-51c, D23). A host-level (non-tenant) job slot is not added; the check runs per organization.

## Resolution (Run 9 R7)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aadc4fa (QA, before the code; WIP dc7ccad2); code d9474f6a, 8905482b (M110 and the R7 backend, R6 create routes require an operation id), aef55744 and 09370625 (screens), c783caa8 (D1 signing time, D2 retained records stay readable), 647ef36a and 66e1c9cb (K740: the database clock on every signing path), 56ddef49, 6915e549, 5af52d5b (QA test fixes and the K741 amendments authorized by the Orchestrator), b83fe43e (release notes Module K section), 0d02d59b and ba750b17 (QA E2E spec fixes).
- Suites: unit R7 9 red -> 9/9, full unit 2220/2220; structural Run9RoundR7 59/73 red -> 73/73 (+ slices 143, 76, 153; release notes 6/6); integration R7 91/93 red -> every R7 class green (Run9.R7 93/93 with isolation); regression Export 263/263, Pack|Run9.R2 183/183, Permit|Hold|Run9.R5 330/330, Run9.R6 59/59, Visibility|Run9.R4 146/146, Audit 442/442, Isolation 1568/1568; signing classes after K740/K741: R2RetentionAnchor 13/13, R3SignatureContent 16/16, R3StepUp 14/14, R3GroupAck 7/7, R3SlotView 4/4, R3Amendment 5/5, R3Certification 7/7, Run3 Signature|Closeout|Seal 115/115; frontend R7 7 red -> 7/7, full 2028/2028; ng build initial 599.00 kB of 600 kB; E2E run9-r7 first pass 1/3 (spec route and selector defects, one screen fix), then 3/3 three times; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r6 + assets-r4 + locations-r4 23/24 then the run9-r6 timing race fixed in the spec (a0379d59) and run9-r6 3/3 three times; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Platform, export protection, release evidence, clock health and pack switch-off are RS for Owner (Gate 5: K717-K742). Deferred UI recorded in finding R9-F22. The orchestrator closes after merge.
- This entry: the clock settings write directly as an organization rule-set version (K729, for a ruling); the time of record of every signature is the database clock (K740).
