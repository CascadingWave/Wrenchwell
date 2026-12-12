---
id: PEN-01
title: "Clock rule types as data"
module: "Pack enablement (PEN, Module K) - clock engine"
priority: Must
phase: "run3, run9"
slice: S3
round: "R1"
status: Resolved
tag: REUSE
source: "Runs/Run3/work/s2_rows.md (Module K hooks); Module K PEN-01 (1a-S); CG-01; decision PK8, PK9; Addendum Run 4 D20 and amendment A6; FunctionalSpec_Wrenchwell_Clocks_v1.md sections 4, 5, 6.1, 7.1, 14"
parent: "PEN-01 (Module K). Run 3 deferred it to the Run 4 S3 clock engine (Run 3 rulings R-16, Addendum Run 3 D17). Re-opened for Run 4 (amendment A6). Round R1, built with PMS-21."
decisions: ["Addendum D20", "Addendum D4", "Addendum D24", "Addendum D25", "PK8", "PK9", "R-16 (Run 3)", "Run 9 D4", "Run 9 D28", "Run 9 D31"]
owner-overlap: "PMS-21 deadline clock (consumes the templates), WOM-06 response clock (existing, minutes, untouched), PLN-08 calendar exceptions, PLN-09 site zone and the date class, PMS-14 retire block"
screens: ["scr-clk-template-list", "scr-clk-template-form"]
components: []
---

# PEN-01 - Clock rule types as data

## Requirement

Full source text: "**Clock rule types as data.** A deadline-clock template (PMS-21) can define its length in days or months, a **fixed calendar date** (for example March 1 of the next year), a **cap computed from two inputs** (\"30 days after delivery, but not more than 180 days from the start\"), and **working-day counting** from the site calendar (PLN-08). Each template stores its counting parameters: whether the start day counts, whether the end day is inclusive, and whether a deadline on a non-working day rolls forward, back or not at all. **Acceptance:** for each rule type, a test table of start date and expected due date passes using template data only (no code change), with all arithmetic in site-local dates (PLN-09)"

Built in Run 4 round R1 (Addendum D20). Screens: scr-clk-template-list, scr-clk-template-form (with the "Try it" calculator). Permission area: clocks (`clocks.administer` to create, version and retire; `clocks.view` to read). Audit: `clocks.template.created`, `clocks.template.versioned`, `clocks.template.retired` (clock instances keep the existing `workorders.clock.*`).

REUSE (confirmed paths, grounding_A sections 2 and 5): `app.work_order_clock` with `rule_type` and `parameters` jsonb in `backend/src/Wrenchwell.Data/Migrations/Sql/M030_WorkOrderCore.sql` and `backend/src/Wrenchwell.Modules.Work/WorkOrderClocks.cs` (the WOM-06 response clock, kind minutes, untouched); the site calendar `backend/src/Wrenchwell.Modules.Tenancy.Contracts/BusinessClock.cs` (`CalendarView`: weekly pattern, `closed` and `extra_working_day` exceptions, yearly repeat); `Data\RuleLookup.cs` for rule data; the unimplemented `IDeadlineClockExtension` in `backend/src/Wrenchwell.Packs.Contracts/PackContracts.cs` (left as a seam); the table recipe of M030; the `RuleGovernedLiteralTests` pattern for the structural test.

NET-NEW: `clock_template` and `clock_template_version` (code, version, effective dates, citation, kind duration | fixed_date | capped | working_days, unit, length, cap days, cap anchor, fixed month and day, `start_day_counts`, `end_inclusive`, `roll` forward | back | none); the pure function `ComputeDue(templateVersion, startLocalDate, calendar, secondInputLocalDate?)` returning the due date and a plain-words explanation; the link from a clock to a template version; the table-driven test file (data, not code); the structural test that bans literal clock lengths; the "Try it" calculator endpoint; migration M046 (widens the `rule_type` CHECK, which allows only `minutes` today). AI never computes or alters a due date.

### Run 3 deferral (history kept)
Run 3 recorded this entry as DEFERRED to Run 4 (Run 3 ruling R-16 and Addendum Run 3 D17): "Run 3 has no deadline-clock template table; PMS-21 belongs to slice S3, and Module K itself says the hook is 'S3 clock engine built with a rule-type field'. Adding an empty column in S2 would be speculative." Run 3 built only the shared shape: the WOM-06 response clock stores `rule_type` (CHECK allowing only the minutes rule today) and a `parameters` jsonb column, so the S3 engine reuses the shape. The Run 3 acceptance items (AC1 deferral recorded, AC2 response clock uses the shared shape: a 3 day rule started 2026-03-02 gives 2026-03-05 and a later site zone change does not move stored due dates, AC3 an unsupported rule type is refused) are kept as regression checks in PEN-01-AC9 and AC10 below. Decision register: Run 3 R-16.

### Rule types and their template data (Clocks spec 4.1 and 5)
| Kind | Template data | Computation (site-local dates only) |
|---|---|---|
| duration (days) | unit days, length, start_day_counts, end_inclusive, roll | start + length days; if start_day_counts, minus one day |
| duration (months) | unit months, length | AddMonths from the start with month-end clamp; start_day_counts subtracts one day |
| fixed_date | fixed_month, fixed_day, fixed_year_offset | next occurrence strictly after the start date, plus offset years; 29 Feb falls on 28 Feb in a non-leap year |
| capped | length and unit (duration or working_days), cap_days, cap_anchor start or second_input | due is the earlier of the base and the cap; a roll never passes the cap |
| working_days | length, start_day_counts | start moved forward length working days of the site calendar (start day excluded unless start_day_counts) |

Defaults (data on each version, orchestrator defaults to confirm with a practitioner, PK9): start_day_counts false, end_inclusive true, roll none, no calendar means Monday to Friday and the explanation says so.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: due-date rules that roll on weekends must be data, not code, once PM schedules exist [INF].
- Walter Fontaine [SME]: statutory deadlines depend on counting rules (start day, inclusive end); they are tested by a table, not claimed as compliance. The product ships no citation and no statutory template [V grounding_B2].
- Fixed-date and two-input cap rules are [U] until a practitioner supplies real cases. The expected dates below are arithmetic consequences of the stated defaults, not legal advice.
- The PEN-01 source text anchors the 30 days of the two-input example on the delivery date (second input) and the cap on the start; Clocks spec 5 step 4 says "base = the duration or working_days result of the length" without naming the anchor. This entry reads it as: when a second input is supplied the base counts from the second input and the cap counts from the cap anchor (start). Open question OQ1.
- Roles, audit, retention: RS. Clock templates and versions are retained, never purged (D25); clock records on regulated work are retained.

## Acceptance

All dates are site-local dates at a site in America/Chicago with the standard calendar (Monday to Friday working, no exclusions) unless the row says otherwise. Weekday in brackets. The test table ships as a data file read by the unit test; a changed row changes the result with no code change (AC1).

### PEN-01-AC1: Table of expected due dates passes from template data only

- **Given** the template data rows of the tables in AC2 to AC8 loaded as test data
- **When** `ComputeDue` runs for every row
- **Then** every due date equals the expected date, the explanation lists each step, and editing a data row (for example length 30 to 45) changes the result without a code change or a rebuild of any rule class

### PEN-01-AC2: Duration in days, start day counted or not, end inclusive or not

| Row | Start | Length | start_day_counts | end_inclusive | Roll | Expected due |
|---|---|---|---|---|---|---|
| D1 | 2027-03-01 (Mon) | 30 days | false | true | none | 2027-03-31 (Wed) |
| D2 | 2027-03-01 (Mon) | 30 days | true | true | none | 2027-03-30 (Tue) |
| D3 | 2027-03-01 (Mon) | 30 days | false | false | none | 2027-03-30 (Tue), shown as "complete before 31 Mar" |
| D4 | 2027-03-08 (Mon) | 7 days | false | true | none | 2027-03-15 (Mon), unaffected by the 14 Mar DST change |

- **Given** each row as template data
- **When** the due date is computed
- **Then** it equals the expected date

### PEN-01-AC3: Duration in months with month-end and leap rules

| Row | Start | Length | Roll | Expected due |
|---|---|---|---|---|
| M1 | 2027-01-31 (Sun) | 1 month | none | 2027-02-28 (Sun) |
| M2 | 2028-01-31 (Mon) | 1 month | none | 2028-02-29 (Tue, leap year) |
| M3 | 2028-02-29 (Tue) | 12 months | none | 2029-02-28 (Wed) |
| M4 | 2027-01-31 (Sun) | 1 month, start_day_counts true | none | 2027-02-27 (Sat) |

- **Given** each row
- **When** computed
- **Then** the month-end clamp applies (last day of the shorter month) and the result equals the expected date

### PEN-01-AC4: Fixed calendar date

| Row | Start | Template | Expected due |
|---|---|---|---|
| F1 | 2026-12-10 (Thu) | fixed 1 March, offset 0 | 2027-03-01 (Mon) |
| F2 | 2027-03-05 (Fri) | fixed 1 March, offset 0 | 2028-03-01 (Wed) |
| F3 | 2027-03-01 (Mon) | fixed 1 March, offset 0 | 2028-03-01 (Wed), the occurrence must be strictly after the start |
| F4 | 2026-12-10 (Thu) | fixed 1 March, offset 1 | 2028-03-01 (Wed) |
| F5 | 2027-03-01 (Mon) | fixed 29 February, offset 0 | 2028-02-29 (Tue) |
| F6 | 2028-03-01 (Wed) | fixed 29 February, offset 0 | 2029-02-28 (Wed, non-leap year) |

- **Given** each row
- **When** computed
- **Then** the due date equals the expected date and a start date after this year's occurrence yields next year's

### PEN-01-AC5: Working-day counting from the site calendar

| Row | Start | Length | start_day_counts | Calendar exceptions | Expected due |
|---|---|---|---|---|---|
| W1 | 2027-03-05 (Fri) | 5 working days | false | none | 2027-03-12 (Fri) |
| W2 | 2027-03-05 (Fri) | 5 working days | true | none | 2027-03-11 (Thu) |
| W3 | 2027-03-01 (Mon) | 10 working days | false | none | 2027-03-15 (Mon) |
| W4 | 2027-03-01 (Mon) | 5 working days | false | 2027-03-04 closed | 2027-03-09 (Tue) |
| W5 | 2027-03-01 (Mon) | 5 working days | false | 2027-03-10 closed (after the window) | 2027-03-08 (Mon) |
| W6 | 2027-03-05 (Fri) | 30 working days | false | none | 2027-04-16 (Fri) |
| W7 | 2027-03-06 (Sat) | 1 working day | false | 2027-03-06 extra_working_day (Saturday worked) | 2027-03-08 (Mon) |

- **Given** each row and the calendar of the row
- **When** computed
- **Then** the due date equals the expected date, non-working days and `closed` exceptions are skipped, an `extra_working_day` counts as working, and a site with no calendar uses Monday to Friday and the explanation says "No site calendar; Monday to Friday assumed"

### PEN-01-AC6: Roll forward, roll back, roll none

| Row | Start | Template | Raw date | Roll | Expected due |
|---|---|---|---|---|---|
| R1 | 2027-03-05 (Fri) | 30 days | 2027-04-04 (Sun) | none | 2027-04-04 (Sun) |
| R2 | 2027-03-05 (Fri) | 30 days | 2027-04-04 (Sun) | forward | 2027-04-05 (Mon) |
| R3 | 2027-03-05 (Fri) | 30 days | 2027-04-04 (Sun) | back | 2027-04-02 (Fri) |
| R4 | 2027-01-31 (Sun) | 1 month | 2027-02-28 (Sun) | forward | 2027-03-01 (Mon) |
| R5 | 2027-01-31 (Sun) | 1 month | 2027-02-28 (Sun) | back | 2027-02-26 (Fri) |
| R6 | 2027-03-01 (Mon) | 30 days | 2027-03-31 (Wed, working) | forward | 2027-03-31 (Wed), no change on a working day |

- **Given** each row
- **When** computed
- **Then** the due date equals the expected date, and a calendar exclusion on the raw date rolls the same way as a weekend

### PEN-01-AC7: Cap computed from two inputs, cap wins

| Row | Start | Second input (delivery) | Template | Base | Cap | Expected due |
|---|---|---|---|---|---|---|
| C1 | 2027-01-04 (Mon) | 2027-02-01 (Mon) | 30 days after the second input, cap 180 days from the start | 2027-03-03 (Wed) | 2027-07-03 (Sat) | 2027-03-03 (Wed), base is earlier |
| C2 | 2027-01-04 (Mon) | 2027-06-20 (Sun) | 30 days after the second input, cap 180 days from the start | 2027-07-20 (Tue) | 2027-07-03 (Sat) | 2027-07-03 (Sat), the cap wins and is not rolled |
| C3 | 2027-01-04 (Mon) | none | 200 working days, cap 180 calendar days from the start | 2027-10-11 (Mon) | 2027-07-03 (Sat) | 2027-07-03 (Sat) |
| C4 | 2027-03-05 (Fri) | none | 30 days, roll forward, cap 30 days from the start | 2027-04-04 (Sun) rolls to 2027-04-05 | 2027-04-04 (Sun) | 2027-04-04 (Sun), a roll never passes the cap |

- **Given** each row
- **When** computed
- **Then** the due date is the earlier of base and cap, the explanation says which one won, and a capped template saved with no cap_days or with a second-input anchor and no second date is refused (AC10)

### PEN-01-AC8: All arithmetic uses the site-local date, not the UTC date

| Row | Site zone | Start instant (UTC) | Site-local start date | Template | Expected due |
|---|---|---|---|---|---|
| Z1 | America/Chicago (UTC-6) | 2027-01-01T05:30Z | 2026-12-31 | 30 days | 2027-01-30 (Sat) |
| Z2 | Pacific/Auckland (UTC+13) | 2027-03-01T12:30Z | 2027-03-02 | 30 days | 2027-04-01 (Thu) |
| Z3 | Asia/Kolkata (UTC+5:30) | 2027-03-01T19:00Z | 2027-03-02 | 30 days | 2027-04-01 (Thu) |

- **Given** each start instant and the site zone
- **When** the clock start date is derived and the due date computed
- **Then** the site-local date is used (not the UTC date), the due date equals the expected date, and changing the site time zone later does not move the stored due date of a started clock (the zone in force at start is kept, E12)

### PEN-01-AC9: Versioning keeps in-flight clocks on their version; response-clock regression

- **Given** template `leak_repair_30` version 1 (30 days, effective from 2027-01-01) and a clock started 2027-03-01 with due 2027-03-31, then version 2 (45 days, effective from 2027-03-15) published by a user with `clocks.administer`
- **When** a new clock starts on 2027-03-20 and the version 1 clock is read again
- **Then** the new clock records version 2 with due 2027-05-04 (Tue), the in-flight clock still shows version 1 and due 2027-03-31, both records name their version, a published version cannot be edited (a PUT answers 409 `clk_invalid_transition`), and `clocks.template.versioned` is audited with the old and new version
- **And** (regression of the Run 3 shape) a WOM-06 response clock with rule_type minutes still computes as before, and a response template started 2026-03-02 with a 3 day rule has due date 2026-03-05

### PEN-01-AC10: Invalid template data is refused (negative)

- **Given** the template form or API
- **When** an administrator saves length 0, a negative length, a length above the rule-data maximum (`clocks.engine.max_length`, default 3660), an unknown unit or kind, fixed month 13, fixed day 31 with month 2 (impossible date), a capped template without cap_days, a regulated template without a citation, or a second-input anchor with no second date at compute time
- **Then** each is refused with an inline message naming the field, nothing is stored, no audit event is written, and an unsupported rule type sent to the Run 3 response-template save still answers that the rule type is not available there

### PEN-01-AC11: Structural test bans literal clock lengths (negative control included)

- **Given** the structural test in the style of `RuleGovernedLiteralTests` that scans backend source for numeric literals used as clock lengths, caps, fixed dates or counting flags (for example an `AddDays(30)` in clock code or a hard-coded 180 cap)
- **When** the suite runs against the source tree
- **Then** it passes, and a planted fixture file containing a literal clock length makes the same scanner fail (detector control), so the test is proven able to fail

### PEN-01-AC12: "Try it" calculator saves nothing

- **Given** a template form with unsaved changes and a chosen site and start date
- **When** the administrator presses Try it
- **Then** the server runs `ComputeDue` with the site's calendar and zone, shows the due date and the explanation lines, says "Not saved. This does not create a clock", and no clock, no template row and no audit event are created

### PEN-01-AC13: Permission, tenant and site isolation (negative)

- **Given** a user with `clocks.view` only, a user without the clocks area, and a user of organization B
- **When** the first posts a new template or a new version, the second opens the template list, and the third opens a template of organization A
- **Then** the first gets 403, the second gets 403 and no menu item, the third gets 404, and no `clocks.template.*` audit event is written for any of them; a template used by a site outside the viewer's sites shows no clock detail for that site

### PEN-01-AC14: Retire keeps running clocks

- **Given** a template with two running clocks
- **When** an administrator retires it
- **Then** no new clock can start from it, the two running clocks continue on their version and still breach and warn on schedule, `clocks.template.retired` is audited, and a retired template cannot be made active again (publish a new template)

## Out of scope here

Pause and resume, hour-based clocks and statutory template packs (PEN-02 to PEN-05, backlog; instants are stored so they can follow). Extension requests are handled under PMS-21. A chain of templates (next_template) is exercised under PMS-21-AC2.

## Open questions

- OQ1: how the base of a two-input cap anchors (see SME lens notes): confirm with a practitioner and update Clocks spec 5 step 4; the table above follows the PEN-01 source sentence.
- OQ2: defaults start_day_counts false, end_inclusive true, roll none are orchestrator defaults (PK9) until a practitioner supplies real cases.
- OQ3: whether `end_inclusive` false should display "complete before" or shift the stored due date; built as in the Clocks spec (stored due date is the day before).

## Test notes

unit: the tables in AC2 to AC8 as a data file (JSON or CSV) read by one test over template data; time zone rows for America/Chicago, Pacific/Auckland, Asia/Kolkata, plus DST and leap rows. structural: the literal-length ban with its detector control (AC11). integration: clock_template isolation class with negative control, version immutability, retire. e2e: `run4-r1.spec.ts` Try it calculator and template form. Run 3 regression: the WOM-06 response clock tests stay green.

## Resolution (Run 4)

- Evidence: Run 4 rounds R1a-R1c on branch feature/20261104-wrenchwell-run4 (commits bfd14f4, 1a9761e and the R1c commit). clock_template(+version) as data (M046), ClockComputation.ComputeDue over the AC2-AC8 table shipped as data (clock_due_cases.json), literal-length structural ban with detector control, /api/v1/clocks/templates (create, version, retire, Try it saves nothing), scr-clk-template-list/-form. Tests: Unit Run4/ClockComputeDueTests; Structural Run4RoundR1aTests; Integration Run4/ClockTemplateApiTests; vitest clocks-r1c; E2E run4-r1.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Run 9 amendment

Re-opened for Run 9 round R1 (K1 clocks and calculation). Grounding K1 tags this row REUSE: the five rule types and their counting parameters are built and Closed (Run 4, M046, `ClockComputation.ComputeDue`, `clock_due_cases.json`). Nothing is rebuilt. The remaining work is limited to what the later R1 rows change around the template and what the grounding found about wording. Earlier text above is kept.

### Remaining work

1. Regression guard: the R1 migrations (hours unit, pause, minimum wait, clock subject, event start) are additive; the whole `clock_due_cases.json` table and the literal-length ban must still pass unchanged (D4 relaxes `work_order_id` and adds columns only).
2. Try it explanation: the calculator explanation states two facts the grounding found unclear to pack authors: (a) SAF-K1-02, the cap is always counted from the start and `cap_anchor = second_input` makes the LENGTH count from the second date; (b) SAF-K1-03, `fixed_date` is the next occurrence strictly after the start (`March 1 of the next year` needs `fixed_year_offset` 1 when the start is before 1 March).
3. Event start: SAF-K1-04, `clock_template.start_event_code` was stored and never read; PEN-07 now reads it. The arithmetic for an event-started clock is the same `ComputeDue` over the same template data (no second code path).
4. Template versioning: `clocks.template.versioned` carries the new R1 columns (hours, warn and escalation hours, pause rule, minimum wait, repeat policy) in its old and new values.
5. SAF-K1-01 recorded: Run 3 built only `rule_type` and `parameters`; the template tables are Run 4. The entry header and the traceability row already say Run 4 built it.

### Run 9 amendment acceptance

#### PEN-01-AC15: Existing table still passes after the R1 migrations (regression)

- **Given** the rows D1 to D4, M1 to M4, F1 to F6, W1 to W7, R1 to R6, C1 to C4 and Z1 to Z3 of the data file `clock_due_cases.json`, and the database with all R1 migrations applied
- **When** `ComputeDue` runs for every row and the structural literal-length ban runs
- **Then** every due date equals the expected date, no literal clock length, cap or hour count appears in clock code, and the data file is byte-for-byte unchanged

#### PEN-01-AC16: Try it states the strictly-after and cap-anchor facts (SAF-K1-02, SAF-K1-03)

- **Given** a fixed-date template 1 March offset 0 and a start of 2027-03-01, and a capped template with `cap_anchor` second_input, second input 2027-02-01, cap 180 days, start 2027-01-04
- **When** an administrator presses Try it for each
- **Then** the first explanation says "the next 1 March strictly after the start date: 2028-03-01" and the second says "the cap is counted from the start (2027-01-04), the length from the second input (2027-02-01)" with the due date 2027-03-03, and nothing is saved

#### PEN-01-AC17: An event-started clock uses the same arithmetic as a manual start

- **Given** template `test_pack.repair_30` (30 days, `start_event_code` `work_order_completed`) and work order WO-5 completed with business time 2027-03-01 10:00 CST at a Chicago site
- **When** the ClockEventStarter job starts a clock, and separately a user starts a manual clock from the same template with `StartAt` 2027-03-01 10:00 CST on another order
- **Then** both clocks have start date 2027-03-01 and due 2027-03-31, both name the same template version, and replaying the event creates no second clock

#### PEN-01-AC18: Template version audit and isolation after R1 (audit, negative, tenant)

- **Given** an administrator publishes version 2 of a template adding `min_wait_length` 1 hour and a user of organization B who reads the template of organization A
- **When** the version is saved and organization B opens the template id
- **Then** `clocks.template.versioned` is written in the same transaction with old and new values of the added columns, organization B gets 404 `not_found` and sees no row, an event for organization B never starts a clock from A's template, and a version that sets a minimum wait without an early-close mode is refused 422 with the field named

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
