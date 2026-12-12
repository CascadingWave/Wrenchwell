# Runbook: changing a deadline clock template

**Date:** 2026-11-06 (Run 4 round R8 docs, CO-6 AC6). **Applies to:** build `5c42baf` and later. **Who:** an
administrator holding `clocks.administer` on all sites. Requirements: PEN-01, PMS-21; Addendum D20; Clocks spec 6.1;
forks K15 and K27 in `docs/requirements/run4-decision-register.md`.

## Rules that do not change

- **Clock lengths are data, never code.** Durations, fixed dates, caps, working-day rules, warning days and the roll rule
  live in clock template versions (`app.clock_template_version`, M046). No clock length is written in the code; the
  structural test `PEN01_AC11_GivenSourceTree_WhenScanningClockCode_ThenNoLiteralClockLengths` (`backend/tests/Wrenchwell.Tests.Structural/Run4RoundR1aTests.cs`) checks this.
- **A published version is never edited.** `PUT /api/v1/clocks/templates/{id}/versions/{n}` always answers 409
  `clk_invalid_transition`. A change is a NEW version.
- **Clocks already running keep their version.** A deadline clock on a work order points to the template version that
  was in force when it started, and keeps that version and its site time zone for life. A new version applies only to
  clocks started on or after its effective date. Stored due dates are never recomputed.
- AI never computes a clock. The due date comes from the server's `ClockComputation.ComputeDue`.

## Procedure

1. Open Administration, Clock templates (`/clocks/templates`), then the template.
2. Use **Try it** (`POST /api/v1/clocks/templates/try`) with real start dates, including a month end, a site closed day
   and a date near a daylight saving change. Check the computed due date and the explanation lines.
3. **Publish a new version** (`POST /api/v1/clocks/templates/{id}/versions`):
   - Set the effective-from date. It must be after the current version's start and must not be in the past (K27). The
     current version then ends the day before.
   - Enter the citation (the rule, contract or regulation the length comes from) and a reason.
4. Check the audit trail for `clocks.template.versioned` with the old and new values.
5. Tell supervisors that orders already open keep their current due dates. If one open order must follow the new
   rule, that is a decision on that order: use the extension request on the work order clock panel
   (`workorders.clock.retargeted`, decided by a different person with `work_orders.approve`). Do not retire and
   re-create the template for this.

## Retiring a template

`POST /api/v1/clocks/templates/{id}/retire` with a reason (`clocks.template.retired`). This is terminal. Running clocks
keep their version and finish normally; no new clock can start from a retired template.

## If a version was published with a wrong value

You cannot edit or delete it. Publish a corrected version effective from the earliest allowed date (today or later). For
work orders whose clocks started under the wrong version, use the extension request on each order (the requester and the
decider must be different people) so the record shows who changed the due date and why.

## Related: changing a site's time zone

The zone change (`/sites/:siteId/time-zone`, `scheduling.administer`, audited `scheduling.sitetimezone.changed`) takes
effect from today and writes a history row. Running clocks and stored due dates keep the zone they were computed in
(K12, K30).
