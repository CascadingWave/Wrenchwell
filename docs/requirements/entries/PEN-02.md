---
id: PEN-02
title: "Hour-based clocks"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R1"
status: Resolved
source: "Grounding K1 PEN-02; Module K PEN-02; CG-01; F6 HG1, HG8; HCF-20, 21, 25"
tag: PARTIAL
decisions: ["D4", "D3", "D28", "D29", "PK9", "Addendum premise 2"]
owner-overlap: "PMS-21 deadline clock, PEN-01 clock rule types, PLN-09 site zone and date class, PEN-03 minimum wait, PEN-04 pause, PEN-10 review task, ReminderService (PMS-22 shared reminder_log), WOM-06 response clock (untouched)"
screens: ["scr-clk-template-form (existing, new fields: unit hours, warn lead hours, escalation hours)", "scr-clk-template-list (existing)"]
components: []
---

# PEN-02 - Hour-based clocks

## Requirement

Full source text: "**Hour-based clocks.** A clock template can count hours, with early warning and escalation set in hours. Elapsed time is measured in absolute time, so a daylight-saving change neither adds nor removes an hour; times are shown in the site zone. **Acceptance:** a 10-hour clock started at 11 pm the night before a clock change ends 10 real hours later and shows the right local time"

## Grounding

- Tag: PARTIAL. REUSE: absolute `started_at timestamptz`, `site_tz_id` kept on the clock, `SiteDateMath.ResolveLocalTime` (DST gap and overlap), the response-clock habit of counting absolute time, the template tables, the reminder claim table. NET-NEW: the `hours` unit, a due instant on deadline clocks, hour warnings and escalation, an instant breach check, extension and correction of an instant.
- `app.clock_template_version.unit CHECK (unit IN ('days','months','working_days'))` and `ck_clock_template_version_unit` block hours (M046:251, 283-284; Grounding K1 PEN-02).
- `ClockComputation.Length` has only days, months and working days; `Validate` rejects unknown units (`ClockContracts.cs:160-184, 203`).
- `warn_lead_days integer[]` with `0 < ALL (warn_lead_days)` (M046:291); reminders compare whole days (`ReminderService.cs:195-204`).
- Breach compares dates: `SiteDateMath.Today(...) > DueLocalDate` (`DeadlineClocks.cs:432, 472`); index on `(org_id, due_local_date)` (M046:374).
- `ClockUnits.All` is `[Days, Months, WorkingDays]` (`ClockContracts.cs:22`); no hits for `hours`, `warn_lead_hours`, `due_at`.
- SAF-K1-05: `clocks.engine` rule set holds only `max_length` (`system-seed.json:478-479`); the Clocks spec and the K text assume hour values. Resolution: this row adds `max_length_hours` and `hour_check_minutes` to the `clocks.engine` rule data.
- SAF-K1-06: `clock_template_version.escalation_role_id` is stored and snapshotted but nothing reads it. Resolution: this row builds a consumer for hour clocks only; the day-clock escalation stays unread and is recorded as OQ-K1-3 in the K1 spec.
- SAF-K1-07: the `ZoneAt(site, instant)` function named in a comment does not exist. Resolution: not needed; the zone in force at start is kept on the clock (`site_tz_id`), and times are shown by converting the stored instant with that zone.

## Design

Data (additive; new migration for the clock engine, number assigned at build):
- `app.clock_template_version`: widen `unit` CHECK to add `'hours'` (drop and re-add `ck_clock_template_version_unit` and the column CHECK under the same names, NOT VALID then VALIDATE, M046 technique); add `warn_lead_hours integer[]` (`0 < ALL`), `escalation_hours integer[]` (hours after the due instant at which `escalation_role_id` is told again). A CHECK allows `hours` only when `kind = 'duration'` (fixed date, capped and working-day rules are day rules; refused with a field message).
- `app.work_order_clock`: add `due_at timestamptz NULL` (set only for hour clocks), `last_warned_hours integer NULL`, `last_escalated_hours integer NULL`, `new_due_at`-style instants on the extension and correction rows (`previous_due_at`, `new_due_at`, `timestamptz NULL`). `due_local_date` stays NOT NULL and holds the site-local date of `due_at` in `site_tz_id`, so `ck_work_order_clock_deadline` still holds (D4: relaxing and adding only, disclosed).
- Rule data in `clocks.engine` (system-seed): `max_length_hours` (default 8760), `hour_check_minutes` (default 5). No literal hour length in code (the PEN-01 structural ban is extended to hours).

Service:
- `ClockComputation.ComputeDueInstant(rule, startInstant)` returns `startInstant + length hours` as a `DateTimeOffset` (absolute; DST-safe because no local arithmetic). `DeadlineClocks.NewClockAsync` branches on unit hours: stores `due_at`, `due_local_date = ToSiteLocalDate(due_at, zone)`, explanation lines in the site zone ("Started 2027-11-06 23:00 CDT, plus 10 hours of real time, due 2027-11-07 08:00 CST").
- `DeadlineClocks.BreachDueAsync` compares `due_at <= clock.UtcNow` for hour clocks and the existing date compare for day clocks. A new Worker job `HourClockJobs` (registered in `OrganizationJobs.cs`, runs every Worker cycle, at most every `hour_check_minutes`) sends warnings at `due_at - lead` and escalation at `due_at + escalation_hours`, claiming each through `app.reminder_log` (item_type CHECK widened additively with `clock_hours_warning` and `clock_escalation`, pattern of M062 and M066) so a replay sends nothing twice.
- Extension and correction of an hour clock use the same approved-by-other-person path; the new due must be an instant later than the current due and not later than `original due_at + extension_cap_days x 24 real hours` (documented in the form help).

API (permission area.verb reused):
- `POST /clocks/templates` and `POST /clocks/templates/{code}/versions` accept `unit: hours` (`clocks.administer`); `POST /clocks/templates/try` returns `due_at` and `due_local` (saves nothing, `clocks.view`).
- Clock read models (`GET /work-orders/{id}/clocks`, `GET /clocks/instances`) add `due_at` (UTC), `due_local` (site zone text with zone abbreviation), `site_tz_id`, `remaining_seconds`.

Audit and retention: existing `workorders.clock.started`, `workorders.clock.breached`, `workorders.clock.retargeted` (extension and correction) and `clocks.template.versioned` carry the new fields in old and new values; no new event. Retention record types unchanged (clock rows follow their existing record types). RS: audit (rows written in the same transaction as the state change).

Thin screens: the existing clock template form gets Unit = Hours, warn lead (hours) and escalation (hours) fields and the Try it result shows the instant in the site zone; no new screen.

Protected attributes: hours length, warn leads and escalation hours are template data edited under `clocks.administer`; AI never sets or moves a due instant (PMS-21 text; D30).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: a technician reads "due 08:00 CST" on the phone and must not do arithmetic across the clock change; show the zone abbreviation next to every instant.
- Walter Fontaine [SME]: a clock that is counted in real hours is a stored arithmetic result; show the start instant, the length and the zone in the explanation so an auditor can recompute it by hand.

## Acceptance

### PEN-02-AC1: Ten hours across the autumn clock change (source acceptance)

- **Given** a template `test_pack.fire_watch_10h` (kind duration, unit hours, length 10) and a site in America/Chicago, where the clock goes back on 2027-11-07 at 02:00 CDT
- **When** a clock is started with `StartAt` 2027-11-06 23:00 CDT (2027-11-07T04:00:00Z)
- **Then** `due_at` is 2027-11-07T14:00:00Z, shown as "2027-11-07 08:00 CST" (not 09:00), `due_local_date` is 2027-11-07, and the explanation names the zone change

### PEN-02-AC2: Ten hours across the spring clock change

- **Given** the same template and a site in America/Chicago, where the clock goes forward on 2027-03-14 at 02:00 CST
- **When** a clock is started at 2027-03-13 23:00 CST (2027-03-14T05:00:00Z)
- **Then** `due_at` is 2027-03-14T15:00:00Z, shown as "2027-03-14 10:00 CDT" (not 09:00), exactly 10 real hours later

### PEN-02-AC3: Warning and breach in hours, sent once

- **Given** a 10-hour clock started 2027-06-01T14:00:00Z with `warn_lead_hours {4, 1}` and `escalation_hours {2}`, due 2027-06-02T00:00:00Z
- **When** the hour job runs at 20:02Z, again at 20:07Z, at 23:03Z and at 00:01Z (06-02)
- **Then** the 4-hour warning is sent once (the second run finds the `reminder_log` claim and sends nothing), the 1-hour warning is sent once at 23:03Z, `workorders.clock.breached` is written once at 00:01Z, the escalation notice goes to the escalation role at or after 02:00Z, and `due_local_date` stays 2027-06-01 for the Chicago site

### PEN-02-AC4: Invalid hour templates are refused (negative)

- **Given** the template form or API
- **When** an administrator saves unit hours with kind fixed_date, with kind working_days, with kind capped, with length 0, with length 8761 when `max_length_hours` is 8760, or with `warn_lead_hours {12}` on a 10-hour template
- **Then** each is refused 422 with the field named ("Hours are allowed only for duration templates", "Length must be 1 to 8760 hours", "A warning lead must be shorter than the clock length"), nothing is stored and no audit event is written

### PEN-02-AC5: Tenant and site isolation with a negative control

- **Given** an hour clock of organization A and an hour clock of organization B, and a user of A limited to site "North" while the clock belongs to site "South"
- **When** a user of B reads A's clock id, and the out-of-site user of A reads it, and the owner of each reads their own clock (negative control)
- **Then** both strangers get 404 `not_found` and see no row, no count and no list entry; the owners read their clocks normally

### PEN-02-AC6: Audit in the same transaction

- **Given** an hour clock is started
- **When** the transaction commits
- **Then** `workorders.clock.started` exists in the same transaction with `due_at`, `site_tz_id` and the template version; when the audit insert is forced to fail the clock row is not stored

### PEN-02-AC7: Extension of an hour clock keeps the cap in real hours

- **Given** a 10-hour clock due 2027-06-02T00:00:00Z whose template allows `extension_cap_days` 1
- **When** a requester asks for a new due of 2027-06-02T20:00:00Z, and later for 2027-06-03T06:00:00Z, each with a reason, approved by a different person
- **Then** the first extension is accepted (20 hours past the original due, within 24), the second is refused 422 "The new due time is more than 24 hours after the original", and a requester approving their own request is refused 403

### PEN-02-AC8: Idempotent breach with two workers (concurrency)

- **Given** two Worker instances run the hour job at the same moment on a clock past its due instant
- **When** both reach the clock
- **Then** exactly one `workorders.clock.breached` row exists (row_version conflict, the loser reads the clock as breached and skips)

## Resolution (Run 9 R1)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 001e535 (R1a) and bb5d058 (R1b) by the QA Engineer subagent before the code; code 03f7f06 (calculation registry), bfe6c56 and c726925 (clock engine, review tasks, calculated step, PM hooks, M084-M087), 8eceb1d (screens and E2E).
- Suites: backend unit 2209/2209; structural Run 9 R1 green (AM01_AC3 included once these entries are Resolved); integration Run9 214/214, Clock|Deadline|Pm|Reminder|SiteSchedule 557/557, Checklist|Step|Grants|Provisioning|Isolation 1372/1374 then 46/46 after K569 (the remaining red is the pre-existing order-dependent R9-F1); frontend unit 1799/1799; E2E run9-r1 3/3 three times; route sweep green; clock and PM chains 22/22.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack (not live-auth-owed: no security finding resolved by static proof here). The orchestrator closes after merge.
