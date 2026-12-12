---
id: CO-1
title: "Carry-over CSE-15: reopen window counted from the FIRST close, by business date"
module: "Work orders (WOM) - closeout and addenda"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_C.md section 1b row CSE-15 and section 3 (Clocks); Runs/Run3/Gate5_Report_Run3.md sections 2.1 and 5 (CSE-15, ruling 3); Addendum Run 4 D26"
parent: "CSE-15 (Run 3 Gate 4 review, ruled). Round R1."
decisions: ["Addendum D26", "Addendum D4", "Run 3 ruling 3", "Run 3 D9, D10"]
owner-overlap: "WOM reopen transition, PLN-09 site-local date arithmetic, PMS-12 completion advance (completion corrections by addendum)"
screens: ["scr-wom-detail"]
components: []
---

# CO-1 - Reopen window counted from the first close

## Requirement

Run 3 built a 7 day reopen window that restarts at every close and counts exactly 168 hours in UTC. The ruling (Run 3 ruling 3) is: count from the FIRST close, and compare business dates, not exact UTC hours. This is a Tier 1 behaviour change and is listed for Scott. The window length stays 7 days (Scott asked to confirm it; do not change it here) [V grounding_C section 1a].

REUSE (confirmed): `ReopenRules.Check(ReopenFacts, windowDays, now)` and `ReopenFacts(..., LastClosedAt)` in `backend/src/Wrenchwell.Modules.Work.Contracts/AddendumContracts.cs`; the site date helper `WorkOrderNotices.SiteDateAsync` in `backend/src/Wrenchwell.Modules.Work/WorkOrderNotices.cs`; the audit event for reopen already in `WorkOrderEvents`. NET-NEW: a first-closed-at fact (derived from the status history, not a new column if the history suffices; Developer decides), the business-date comparison using the site zone from the PLN-09 date class, the "last allowed date" shown to the user (the verdict already returns `LastAllowedDate`). Why Run 4: clock and time handling work in R1 touches the same arithmetic; a window that restarts at each close lets an order be reopened indefinitely.

Decision: the window runs from the first close of the order; later closes after a reopen do not restart it; the last allowed date is the site-local date of the first close plus 7 days; the comparison is by site-local date so a close at 23:50 local with a UTC date of the next day counts for the local date. Sealed regulated orders are still refused for reopen, addenda only (unchanged).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a closed record that can be reopened forever is not closed; the window must not restart [V grounding_C 1b].
- Marcus Delacroix [SME]: planners think in dates ("until next Tuesday"), not hours; the screen shows the last allowed date with the site zone label [INF].
- Whether 7 days is the right length remains Scott's confirmation [V grounding_C 1a]; the entry does not change it.
- Orders closed before Run 4 with only their last close time known: first close is read from status history; where history is absent the existing last close is used and the case is listed [INF].
- Roles/audit: RS. Reopen audit already records actor and reason; no new permission.

## Acceptance

### CO-1-AC1: Window counts from the first close

- **Given** an order first closed on Monday 2 November, reopened on Wednesday 4 November and closed again on Friday 6 November
- **When** a user with work_orders.reopen tries to reopen on Tuesday 10 November
- **Then** the reopen is refused because the window ended on 9 November (first close plus 7 days), the message shows the last allowed date and the site zone label, and the second close did not restart the window

### CO-1-AC2: Business date, not exact hours

- **Given** a site in America/Chicago and an order first closed on 2 November at 23:50 local (UTC date 3 November)
- **When** a reopen is attempted on 9 November at 23:00 local and again on 10 November at 00:10 local
- **Then** the first is allowed (last allowed date is 9 November local) and the second is refused, and the same results hold across a DST change inside the window

### CO-1-AC3: Reopen within the window still works and is audited

- **Given** an order closed 3 days ago and a user with work_orders.reopen at the order's site
- **When** they reopen it with a reason
- **Then** the order returns to its prior open state, `workorders.workorder.reopened` is audited with actor and reason, and the first-close date is unchanged

### CO-1-AC4: Sealed regulated order unchanged (negative)

- **Given** a sealed regulated order inside the 7 day window
- **When** a reopen is attempted
- **Then** it is refused with the sealed-regulated message and the addendum path is offered, exactly as before

### CO-1-AC5: Permission and scope (negative)

- **Given** a user without work_orders.reopen, a user of organization B, and a user at another site
- **When** each attempts to reopen the order
- **Then** the first gets 403 with the button disabled and a reason, the other two get 404, and no status event is written

## Out of scope here

Changing the window length (stays 7 days pending Scott), the reopen UI redesign, the display of comments after close.

## Open questions

- Backfill for orders closed before this fix (history-based first close; listed for Scott).

## Test notes

unit: ReopenRules table with fake clock around DST and local midnight. integration: reopen after two closes, isolation 404. e2e: not needed beyond the existing reopen flow.

## Resolution (Run 4)

- Evidence: Run 4 round R1b on branch feature/20261104-wrenchwell-run4. ReopenRules counts the window from the FIRST close by site-local business date (ReopenFacts.FirstClosedAt + SiteTimeZone); refusal names the last date and zone. Tests: Unit Run4/CarryOverR1UnitTests (CO1_*), Integration Run4/CarryOverR1Tests (CO1_*), Run3 ReopenRulesTests boundary rows re-based (disclosed).
- Disposition: resolved, verified by automated tests; not yet live-verified in a walk (Gate 5).
