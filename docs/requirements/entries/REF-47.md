---
id: REF-47
title: "Significant leaks inside the original period"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R4"
status: Resolved
source: "F5 file row REF-47 (F5-REF-47-1..2); grounding G3 (REF-47)"
tag: PARTIAL
decisions: ["RR12", "RR25 (report source, R7 uses it)", "RR29"]
owner-overlap: "REF-42 (leak flags), REF-43 and REF-44 (verification dates), REF-46 (recorded extension keeps the original due), REF-37 (clock), REF-67 (R7 reports), RPT-15"
screens: ["refrigerant/exceedances/:id (original period exceptions)", "Safety and compliance dashboard tile refrigerant.original_period_exceptions"]
components: ["OriginalPeriodReader", "public OriginalDueLocalDateAsync read on the clock view", "report source pack_original_period_exceptions", "dashboard tile refrigerant.original_period_exceptions"]
---

# REF-47 - Significant leaks inside the original period

## Requirement

**Significant leaks inside the original period.** For each leak a technician flags as significantly contributing and not needing more time, the pack checks that repair and verification are recorded within the original window and flags an exception on the compliance dashboard [V S84 84.106(f)(2)]. Acceptance (F5): a leak so flagged repaired on day 35 shows "outside the initial period".

Priority: Should (Pack-1). Source (F5): S84 84.106(f)(2); S82 82.157(f)(2). Open question: who decides "significantly contributing" (Q6); the pack never computes it.

## Grounding

Tag: PARTIAL. Source: G3 REF-47.

- Leak entries carry booleans `significant_contributor` and `no_more_time_needed` and dates (REF-42). Manifest `dashboard_tiles` and `report_definitions` exist (`Reporting/PackReportingHandlers.cs:59,71`).
- Original period = the original due of the repair clock before any recorded extension; the helpers `OriginalDueLocalDateAsync` (`DeadlineClocks.cs:168`) and `EarliestStartAsync :277` are private (F5-REF-47-1): expose the original due in the clock view (REF-39) and read it here. The extension row keeps the previous due, so the original stays derivable.
- F5-REF-47-2: "significantly contributing" is the technician's input, never computed (Q6).
- No engine change; a read model plus a report source registered as code (report sources are code, G1).

## Design

- `OriginalPeriodReader.Compute(record)`: for each leak entry with both flags true, the original due `D` is the repair clock's original due; the leak is an exception when (a) `repaired_on` is after `D`, or (b) a passing verification for the leak (a `held` test whose `leak_entry_id` is the leak and, for the follow-up, the pass date) is after `D`, or (c) the leak is not repaired and today is after `D`. Each exception row: leak, flags, `D`, the date that missed it, kind (`repaired_late`, `verified_late`, `not_repaired_by_due`).
- Output on the exceedance detail ("outside the initial period") and as report source `pack_original_period_exceptions` (row scope by site, `PackRecordRowScope`) with tile `refrigerant.original_period_exceptions`. A recorded extension does not change `D`.
- No write path, no audit row (a read). The flag values are the technician's; a person changes them as an ordinary leak entry change (REF-42).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance lead lens: the exception list is for the manager to review, wording "outside the initial period", never "violation" [INF].
- Counsel lens: who decides "significantly contributing" is open (Q6); the app takes the technician's flag and shows who set it [U].
- Technician lens: a leak flagged "no more time needed" that is repaired on day 35 is the one she remembers; the list jogs memory [INF].

## Acceptance

### REF-47-AC1: flagged leak repaired on day 35 shows "outside the initial period" (source acceptance)
- **Given** an exceedance at RK-1A with start 2027-03-01 and original repair due 2027-03-31, and a leak flagged `significant_contributor` and `no_more_time_needed`
- **When** Marcus Reyes sets the leak `repaired` with `repaired_on` 2027-04-05 (day 35)
- **Then** the exceedance detail shows the leak "outside the initial period" with kind `repaired_late`, the tile and the report source list it, and the original due shown is 2027-03-31

### REF-47-AC2: repaired and verified inside the period is not an exception
- **Given** the same flags and a leak repaired 2027-03-20 with a `held` initial test 2027-03-22
- **When** the read runs
- **Then** the leak is not listed and the tile count does not include it

### REF-47-AC3: an extension does not move the original period
- **Given** the repair due moved to 2027-06-15 by a recorded extension (REF-46) and a flagged leak repaired 2027-04-20
- **When** the read runs
- **Then** the leak is listed against the original due 2027-03-31 and the clock view shows both dates; an unflagged leak repaired 2027-04-20 is not listed

### REF-47-AC4: verification late, and not repaired by the due date
- **Given** a flagged leak repaired 2027-03-25 whose first held test is 2027-04-02, and a second flagged leak still `identified` on 2027-04-01
- **When** the read runs on 2027-04-01 and 2027-04-03
- **Then** the first appears from 2027-04-02 as `verified_late`, the second appears on 2027-04-01 as `not_repaired_by_due`

### REF-47-AC5: the flag is a person's input, never computed
- **Given** a leak with neither flag and a late repair
- **When** the read runs and a rule or import tries to set the flags
- **Then** the leak is not listed, the flag change by a rule or import is refused (entries are human only), and only Marcus's later change of the flags brings it into the list with his name as the setter

### REF-47-AC6: site scope and isolation with negative control
- **Given** Alpha's exception at Harbor Cold Store, Ravi Shah (Depot South only) and Nadia Cole (Bravo)
- **When** each opens the tile, the report source and the detail
- **Then** Ravi and Nadia see zero rows and 404 for the record (same body as an absent id); negative control NC1: Elena Marsh at Harbor sees the row; NC2: Bravo's own exception shows only to Bravo

## Deferred

Report layout, formula text and export are R7 (REF-67). The decision rule for "significantly contributing" (Q6) stays with counsel.
