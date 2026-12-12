---
id: REF-37
title: "Overdue and warning behavior: stays open, repeats, shows on return to service"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-37 (F5-REF-37-1..5); grounding G3 (REF-37)"
tag: PARTIAL
decisions: ["RR12", "RR29", "Run 12 S-series reminder claims"]
owner-overlap: "PMS-14 and PMS-22 (return to service, reminder service), RPT-15 and RPT-19 (compliance reports, operations page), PLT-27 (notifications), REF-46 (the only way to move a date), REF-29 (R3 templates set warn leads and extension_max_count)"
screens: ["Return to service (existing)", "Safety and compliance dashboard (existing)", "Operations leader page (existing)", "refrigerant/exceedances"]
components: ["OverdueClockNotifier (Scheduling)", "OverdueRegulatedReader (join with review-task clocks)", "reminder_log claim keys overdue:<clock>:<n>", "pack_settings refrigerant.overdue_repeat_hours", "dashboard tile refrigerant.overdue_clocks"]
---

# REF-37 - Overdue and warning behavior

## Requirement

**Overdue and warning behavior.** Open clocks show days remaining and escalate at admin-set lead times through the expiry and reminder service (PMS-22) and notifications (PLT-27, in-app and email in 1a). An overdue clock stays open and visible; nothing closes, extends or moves it automatically. **Return to service** shows all overdue regulated items and open clocks (PMS-14). The operations leader page counts overdue regulated items (RPT-19). Acceptance (F5): a clock past due turns red, appears on the safety and compliance dashboard and on the return-to-service screen, and cannot be extended except by REF-46.

Priority: Must (Pack-1). Source (F5): PMS-14; PMS-22; RPT-19; PLT-58; PR03 3.4. Open question: none.

## Grounding

Tag: PARTIAL. Source: G3 REF-37 and findings 1 to 5.

- Built: the breach job sets a running or extended day clock `breached` once and never closes, extends or moves it (`DeadlineClocks.cs:533-612`); day warnings from `warn_lead_days` for review-task clocks run through the review-task path (`ReviewTaskService.cs:39`, `Retention/InspectionEarlyWarnings.cs:19-60`); RPT-15 and the `cmp.clock_breaches` KPI include review-task clocks of pack records with `PackRecordRowScope`.
- Gaps: (1) the deadline day warning is warn-only and returns nothing once `today > due` (`ReminderService.cs:~201`); the repeating overdue notice (K49 `OverdueThresholdAsync`) exists for PM and inspection items only; (2) `OverdueRegulatedReader` reads asset-subject clocks and overdue PM instances, not review-task clocks (`Scheduling/OverdueRegulatedReader.cs:34-36`); (3) the core extension path would let a second person extend a REF clock, unless `extension_max_count` is 0 (set by the R3 templates, "allows no extensions").
- RR12: REF clocks are review tasks on the exceedance record so the compliance reports and day warnings see them; the reader and the repeat notice are fixed here.
- Not in this row: server clock health (CG15), carried and not built.

## Design

- `OverdueClockNotifier`: per-organization job cycle, for each open regulated review-task clock past its due local date in its stored site zone (not paused, not closed), claims `reminder_log` key `overdue:<clock id>:<n>` with `n = floor(hours since due / refrigerant.overdue_repeat_hours)` and sends the notification type named by the record type's `clock_governance` (`ref_clock_overdue`) to the audience role at that site. Default repeat 24 hours, range 1 to 720. It never closes, extends or moves a date and never auto-assigns.
- `OverdueRegulatedReader` gets the union of breached regulated review-task clocks whose record's appliance field names the asset (the field name is read from `clock_governance.asset_field`).
- Day warnings before the due date come from the template's `warn_lead_days` (R3 content) through the existing review-task warning path; REF adds the tile `refrigerant.overdue_clocks` and the report source `pack_clock_board` (R7 adds its definitions). Informational windows (R3 starts `ref84.extension_request` on every exceedance, and R4 starts the cap clock) are listed in the content `optional` list and are skipped by the notifier, the reader and the tile: a passed request window is shown "no request recorded", never an overdue notice (spec risk 1).
- Extension block: the REF repair, follow-up and request templates ship `extension_max_count 0`; the only route that moves a date is the recorded submission of REF-46.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance lead lens: an overdue legal clock that goes quiet after one notice is how a missed repair becomes a finding; repeat until a person acts, at an interval the site chooses [INF].
- Operations lead lens: counts on the operations page must match the list on the safety dashboard, one number from one query [INF].
- Counsel (PR03 3.4 reading): nothing may silently close or push a regulated date [V F5].

## Acceptance

### REF-37-AC1: a clock past due is red, counted, and shown on return to service (source acceptance)
- **Given** organization Alpha, appliance RK-1A, a repair clock due 2027-03-31 and no recorded extension, today 2027-04-02
- **When** the breach job runs and Elena Marsh opens the exceedance list, the safety and compliance dashboard, the operations leader page and the return-to-service decision for RK-1A
- **Then** the clock is `breached` and red, still open, the tile `refrigerant.overdue_clocks` and the operations count each show it once, RPT-15 lists it, and the return-to-service reader returns the clock with its due date; the due date and status are not changed by any of these reads

### REF-37-AC2: cannot be extended except by REF-46 (negative)
- **Given** the breached clock of AC1 and Elena with `clocks.administer`
- **When** she calls the core `POST /clocks/instances/{id}/extensions`
- **Then** the call is refused (409, "allows no extensions"), the due date is 2027-03-31, no extension row exists, and the only route that can move it is the recorded submission of REF-46

### REF-37-AC3: the overdue notice repeats at the admin interval
- **Given** `refrigerant.overdue_repeat_hours` 24, the clock due 2027-03-31 (site zone Central), the job running every 15 minutes
- **When** the job runs at 2027-04-01 00:30 local, 2027-04-01 12:00, 2027-04-02 01:00 and twice at the same moment on two workers
- **Then** notices are sent at the first and third run only (keys `overdue:<id>:0` and `:1`), the second run and the duplicate worker claim nothing (one `reminder_log` row per key), the clock is still `breached` and open, and the setting changed to 12 hours changes only later keys

### REF-37-AC4: warning before the due date
- **Given** a template warn lead of 7 days (content value) and today 2027-03-24
- **When** the review-task warning path runs
- **Then** one warning reaches the role audience at the site, none reaches a user at another site, and a second run the same day sends none

### REF-37-AC5: paused, closed and informational clocks are quiet
- **Given** a repair clock paused by a mothball (open pause row) and past its original due, a clock closed `not_applicable_start_corrected`, and the engine-started `ref84.extension_request` window of an exceedance with no request, past its day 30
- **When** the notifier, the reader and the tile query run
- **Then** none of the three sends an overdue notice, none appears in the overdue tile or the return-to-service list, and the window row reads "no request recorded"; after the resume of the paused clock the shifted due date decides

### REF-37-AC6: isolation and site scope with negative control
- **Given** Alpha's overdue clock at Harbor Cold Store, Ravi Shah holding the audience role only at Depot South, and Nadia Cole of organization Bravo
- **When** the notifier runs and each user opens the tile and the return-to-service list
- **Then** Ravi and Nadia receive no notice and see no row (same empty result as an absent record), negative control NC1: Elena at Harbor receives the notice and sees the row; NC2: a Bravo overdue clock notifies only Bravo's role

### REF-37-AC7: shared code stays correct for Fleet
- **Given** a Fleet roadside review-task clock and an overdue asset-subject clock from earlier runs
- **When** the new reader join and notifier run
- **Then** the Fleet rows and asset-subject rows appear exactly as before (the Fleet board source cases pass unchanged) and no Fleet clock receives a REF notification type

## Deferred

Server clock health monitoring (CG15) is carried, not built here. The compliance dashboard layout is R7 (REF-67); R4 supplies the tile data. A parent-equipment return to service reading the child appliance clocks is an open question.
