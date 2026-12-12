---
id: REF-32
title: "Time zone: the clock stores the site zone at the start event and counts dates in it"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-32 (AST-01; PLN-09; MOB-10; PR03 4.8); grounding G3 (REF-32); Addendum RR13"
tag: REUSE
decisions: ["RR13", "RR5", "RR12"]
owner-overlap: "REF-09 (R1: transaction stores occurred-at, local date and zone), REF-72 (R7: offline occurred-at), REF-36 (R4: controlled recompute), REF-30 (start), CG19 (site zone history, residual)"
screens: ["Appliance clocks panel (zone and start date)"]
components: ["work_order_clock.site_tz_id and start_local_date (built)", "RefrigerantReviewSubjects (StartLocalDate, SiteTzId override)", "transaction stamp"]
---

# REF-32 - Time zone

## Requirement

A clock stores the **time zone of the site at the time of the start event** and counts dates in it. The occurred-at time converts to that zone before the date is taken. Moving the appliance, or editing the site zone later, does not change a running clock.

Priority (F5 file): Must (Pack-1)

Source (F5 file): AST-01; PLN-09; MOB-10; PR03 4.8; SME:CL, AR

Open question (F5 file): none

## Grounding

Tag: REUSE with one residual (CG19). `SiteTzId` and `StartLocalDate` are stored when the clock is created (`DeadlineClocksRun9.cs:~100-135`), kept for life, and breach and reminders read the stored zone (`DeadlineClocks.cs:583-590`; `OverdueRegulatedReader.cs:39-41`). A later site move or zone edit does not touch a running clock.

- F5-REF-32-1: the acceptance holds when the start instant is the true occurred-at (10:30 pm Central on 1 Mar 2027 is 04:30 UTC on 2 Mar; the local date is 1 Mar).
- F5-REF-32-2 (residual, G3): a clock created later (late event, recompute, candidate confirmed by a person) reads `site.TimeZone` NOW, and the site zone is not effective-dated. R3 closes this for the pack: the refrigerant transaction stores the site zone and local date at post (R1/R2), and `RefrigerantReviewSubjects` passes them as the additive optional `StartLocalDate` and `SiteTzId` so the clock keeps the zone in force when the addition happened.
- F5-REF-32-3: a report of clocks whose zone differs from the current site zone is a query over `work_order_clock.site_tz_id` (R7 report source); correction goes through REF-36.

## Design

- Transaction stamp (R1/R2 contract, conflict C6): `occurred_at` instant, `occurred_local_date`, `site_tz_id`, written at post; immutable (append-only table).
- Hook: when the stamp exists the clock uses it; when absent (older rows) it falls back to today's behaviour (current site zone) and the clock explanation line says "zone from site setting".
- Appliance transfer between sites: the series key stays the appliance (R2 risk: series is per site, R1-FIX F6); a running clock keeps its zone. The transfer rule for the calculation series is R2's; this row only asserts the clock.
- No new endpoint or table; the clocks panel shows start date, zone and "zone differs from current site zone" as a note.
- Audit: none new; `workorders.clock.started` payload already carries zone.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Anil (reliability lens) [SME]: test the transfer of an appliance between two zones during a running clock [INF].
- Priya (admin lens) [SME]: I fixed a wrong site zone three weeks late; clocks made in between must not quietly keep the wrong zone, or I need a list of them [INF].

## Acceptance

### REF-32-AC1: the start date is the site-local date (source acceptance)
- **Given** a Central-time site (America/Chicago) and a technician adding refrigerant at 10:30 pm local on 1 Mar 2027 (04:30 UTC on 2 Mar) that "exceeds"
- **When** the starter creates the `ref84.repair` clock
- **Then** the start date is 1 Mar 2027, the due date is 31 Mar 2027 and the clock stores zone America/Chicago

### REF-32-AC2: moving the appliance does not change the running clock (source acceptance)
- **Given** the AC1 clock and the appliance moved on 10 Mar 2027 to an Eastern-time site
- **When** the clocks panel and the breach job read the clock
- **Then** the start date stays 1 Mar 2027, the zone stays America/Chicago and the due date stays 31 Mar 2027

### REF-32-AC3: editing the site zone later does not change a running clock
- **Given** the AC1 clock and Dana Whitfield correcting the site zone to America/Denver on 12 Mar 2027
- **When** the clock is read
- **Then** nothing changes; a clock created afterwards for a late entry whose transaction stamp says America/Chicago still uses America/Chicago, not the new site zone

### REF-32-AC4: a candidate confirmed weeks later keeps the zone of the addition
- **Given** a recompute-found exceeding run for an addition dated 1 Mar 2027 stamped America/Chicago and the site zone later set to America/New_York
- **When** a person confirms the candidate on 20 Apr 2027 (R4) and the clock starts
- **Then** the clock start date is 1 Mar 2027 in America/Chicago, flagged late discovered

### REF-32-AC5: permission and cross-organization (negative)
- **Given** a user with `clocks.view` and a Bravo administrator
- **When** each reads `GET /clocks/instances/{id}` for the Alpha clock, and the first tries `POST /clocks/instances/{id}/corrections` to change the zone
- **Then** Bravo gets 404; the first reads 200 and the change is refused 403 (zone changes only through the REF-36 path); a technician cannot edit the stamped zone of a transaction (append-only, 409 `immutable`)

### REF-32-AC6: replay and concurrency
- **Given** the same event processed twice, with the site zone edited between the two attempts
- **When** both complete
- **Then** one clock exists and it carries the zone of the first attempt (the stamp), not the edited one

## Deferred

The admin report of clocks whose zone differs from the site zone is R7; the controlled recompute is REF-36 (R4). A full effective-dated site zone history (CG19) is not built.
