---
id: PLN-09
title: "Site time zones and date arithmetic"
module: "Planning and scheduling (PLN)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B2.md section 1 row PLN-09 and Q5; grounding_B1.md Q6; grounding_A.md section 2; Addendum Run 4 D4; Module B row PLN-09"
parent: "PLN-09 (Module B). Round R1."
decisions: ["Addendum D4", "Addendum D24", "PD23", "DE4"]
owner-overlap: "PLN-08 calendar exclusions, PEN-01 and PMS-21 clock arithmetic, PMS-02 calendar trigger, PMS-11 overdue rule, AST-01 site time zone"
screens: ["scr-pln-site-timezone"]
components: []
---

# PLN-09 - Site time zones and date arithmetic

## Requirement

Full source text: "Site time zones stored with each site (AST-01); schedules and due times respect them. All date arithmetic uses site-local dates (PR03 4.8): a monthly PM anchored on a day that a shorter month lacks falls on the last day of that month and returns to the anchor day the next month; 'annual' means 12 calendar months, not 365 days; the time zone is the site's at the time of the work. Clocks and KPIs (PMS-21, PMS-11) use the same arithmetic".

Screen: scr-pln-site-timezone (site zone and its history; every date on every Run 4 screen carries its site zone label). Permission area: scheduling (scheduling.administer to change a zone, scheduling.view to read the history). The zone belongs to the SITE; the organization default zone only seeds new sites (Addendum D4). The brief word "tenant time zone" is the site zone in the source [V grounding_B2].

REUSE (confirmed paths): `app.site.time_zone` NOT NULL IANA (grounding_A section 2); `WorkOrderNotices.SiteDateAsync` in `backend/src/Wrenchwell.Modules.Work/WorkOrderNotices.cs`; `IClock` in SharedKernel; `BusinessDate` in `backend/src/Wrenchwell.Data/BusinessDate.cs` (org zone only); `BusinessClock.WorkingMinutes` DST-correct minutes in `backend/src/Wrenchwell.Modules.Tenancy.Contracts/BusinessClock.cs`; audit writer in the caller's transaction. NET-NEW: one tested server date class (add days, months, years from a stored anchor day, add business days, next working day, roll forward or back, month-end and leap rules, DST), the `site_timezone_history` table (effective-dated, closes CG-13), a tested IANA to Windows fallback table (the custody UTC fallback finding, grounding_C section 1c), the history screen, event `scheduling.sitetimezone.changed`. Business-day arithmetic is NET-NEW: only business MINUTES exist (grounded by search: AddBusinessDays, NextWorkingDay, BusinessDay found nowhere).

Decision (D4): due dates are stored as a local DATE plus the site zone id; instants (UTC) are stored for events, readings and clock starts; "today" is computed per site; the browser formats with Intl only and does no date arithmetic; no 24 hour arithmetic for dates. Tests run in America/Chicago, Pacific/Auckland, a half-hour offset zone (Asia/Kolkata) and the DST edges. A zone change affects future computation only; history and stored due dates do not move.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a planner at one desk schedules sites in different zones; each row must show its own zone, never the viewer's [V grounding_B2].
- Colette (refrigerant clocks) [SME]: clock arithmetic must be exact; a start at 23:30 local on 31 Dec counts as 31 Dec [V grounding_B1 PMS-21 AC6].
- Walter Fontaine [SME]: server time is the time of record for regulated records, device time is also stored (DE4) [V grounding_B1 section 1].
- DST gap and overlap rule for a wall-clock start time that does not exist or occurs twice: documented rule is "gap moves to the next valid minute, overlap takes the first occurrence" [INF], to confirm.
- A site whose zone is later corrected after PMs were scheduled: existing local DATE due values stay, instants are not rewritten [INF]. Legal meaning of "the site's zone at the time of the work" is counsel's call [U].
- Roles/audit/tenant isolation: RS (Ruling for Scott): zone change needs scheduling.administer and is audited with old and new zone and effective date.

## Acceptance

### PLN-09-AC1: Month-end anchor does not drift

- **Given** a monthly fixed schedule anchored on 31 January at a site in America/Chicago
- **When** the next due dates are computed from the stored anchor
- **Then** they are 28 February (29 in a leap year), 31 March, 30 April, 31 May, each computed from the anchor and not from the previous result, and a 29 February 2028 annual anchor gives 28 February 2029 and 29 February 2032

### PLN-09-AC2: Annual means twelve calendar months

- **Given** an annual schedule last completed on 1 March 2027
- **When** the next due date is computed
- **Then** it is 1 March 2028 (a leap year gives no 365 day drift), shown as a date with the site zone label

### PLN-09-AC3: DST day does not shift a due date or the wall-clock time

- **Given** a site in America/Chicago and a work order due on the spring-forward date with a scheduled start of 08:00 local
- **When** the due date and the scheduled start are stored and shown
- **Then** the due date is unchanged, the start is 08:00 local on both sides of the change, a 23 hour or 25 hour day never produces a one-day error, and a Phoenix site and a Chicago site each fire at their own 08:00

### PLN-09-AC4: Zone change affects only the future

- **Given** a user with scheduling.administer and a site with open clocks and stored due dates
- **When** the site zone is changed from America/Chicago to Pacific/Auckland with an effective date
- **Then** a history row is written, `scheduling.sitetimezone.changed` is audited with old zone, new zone, effective date and actor, stored local due dates and UTC instants do not change, new computation uses the new zone, and the screen warns that open clocks keep their instants

### PLN-09-AC5: Invalid zone refused (negative)

- **Given** a user with scheduling.administer
- **When** they save a site with a blank zone, an unknown id such as "Mars/Olympus", or an ambiguous Windows name with no mapping
- **Then** the save is refused with an inline error on the zone field, nothing is written, and the date class never falls back silently to UTC

### PLN-09-AC6: Permission and tenant isolation (negative)

- **Given** a Technician (scheduling.view only), an administrator of organization B, and a site outside the caller's sites
- **When** the Technician posts a zone change and the B administrator requests organization A's site zone history
- **Then** the Technician gets 403 with the control disabled and a reason, the B administrator gets 404, an out-of-site read answers 404 with no hint, and no history row exists for the refused attempts

### PLN-09-AC7: Local-midnight edge in a far-east zone

- **Given** a site in Pacific/Auckland and a work order due 31 March
- **When** it is completed at 00:30 on 1 April local time (still 31 March in UTC)
- **Then** it is counted late because the comparison uses the site-local date, and the completion shows "1 Apr 2027 00:30 NZDT" with the zone label

## Out of scope here

Hour-based clocks and DST-safe hour arithmetic (PEN-02, Run 2 of the pack backlog; instants are stored so it is possible). User time zone preference (a gap in the rulings; the site wins, device zone is ignored for dates).

## Open questions

- DST gap/overlap rule for wall-clock starts [INF].
- Whether `app.site.time_zone` changes made before Run 4 (no history) are backfilled with an effective date of site creation (lean: yes).

## Test notes

unit: date class table tests (America/Chicago, Pacific/Auckland, Asia/Kolkata, DST edges, Feb 29, month end). integration: history table, isolation test class with negative control, record type registration. e2e: change a zone on scr-pln-site-timezone.

## Resolution (Run 4)

- Evidence: Run 4 rounds R1a-R1c on branch feature/20261104-wrenchwell-run4 (commits bfd14f4, 1a9761e and the R1c commit). SiteDateMath (Tenancy.Contracts; zones without ICU, throws on unknown, month-end/leap/DST/business days) + site_timezone_history (M046) + /api/v1/scheduling/sites/{id}/time-zone (change audited scheduling.sitetimezone.changed; effective today only, fork K30) + scr-pln-site-timezone. Tests: Unit Run4/SiteDateMathTests; Integration Run4/SiteTimeZoneApiTests (AC4-AC7, K30); vitest scheduling-r1c; E2E run4-r1.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 1 (Run 4)

- Evidence: Review fix round 1 commits fa29172 and 49833e5 on branch feature/20261104-wrenchwell-run4. F4: a site time-zone change is effective at the server clock; a client effectiveFrom more than 5 minutes away is refused 422. F7: the general site form refuses a zone change (409 site_time_zone_use_dedicated_route); the zone is changed only on the time-zone screen (administer plus reason), and the form shows the zone read-only on edit. Disclosed edit: Config/SitesTests PLT11_AC5 keeps its zone. Tests: ReviewFix1SitesTests F4_*/F7_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Run 9 wording amendment (AM-16)

Amended text (AM-16, Run 9; docs/requirements/run9-amendment-log.md): "The time zone is effective-dated (PEN-17): the zone in force on a date is the one recorded for that date."

Amended by AM-16 (Run 9); history built in Run 4 (M046); edit kinds and ZoneAt by PEN-17.
