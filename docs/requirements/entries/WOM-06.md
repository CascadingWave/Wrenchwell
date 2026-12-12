---
id: WOM-06
title: "Priority levels and response clock"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R1 (head after this commit; tests 99fc579, d9637d9; code 79ca831, bf016d1, 78ee4e9); integration Run3 286/286 and E2E run3-r1, run3-r1b green on the Developer stack; resolved, not yet live-verified by the orchestrator R7 hardening: a priority change on a running clock retargets from elapsed counted time; an order approved after its type approval setting changed always gets a clock (F126)."
source: "Runs/Run3/work/s2_rows.md row WOM-06; docs/requirements/modules/cmms-business-requirements.md line 52; PD21 (response clock, accepted 2026-10-31)"
parent: "WOM-06 (Module A). Evidence SME:MD; CMP; PR03 8.4."
decisions: ["Addendum D13", "Addendum D17", "BR PD21"]
owner-overlap: "WOM-05 hold pauses the clock, WOM-33 delivers breach notices (R3), WOM-34 emergency exemption, PEN-01 clock rule types (deferred)"
screens: ["scr-wom-priority-list", "scr-wom-add", "scr-wom-detail"]
components: []
---

# WOM-06 - Priority levels and response clock

## Requirement

Full source text: "Priority levels are admin-defined with a response target for each (default four: Emergency, Urgent, Routine, Low). **Response clock (accepted by the Orchestrator 2026-10-31, PR03):** starts when the work order is created or reaches Approved, whichever applies first; pauses while On hold (reason recorded); stops when the work order first reaches In progress. On breach, the admin-set action runs (notify supervisor, escalate). Targets are admin-set, to be set with a practitioner."

Screens: scr-wom-priority-list (admin: levels, targets, breach action), scr-wom-add and scr-wom-detail (priority pick, clock state). Permission area: work_orders (administer for the list, edit to set priority).

REUSE: `app.config_list` kind `priority` (grounding_A section 1) for the list; `app.escalation_rule` (WaitMinutes, TargetKind) and `INotifier` for breach notice; the daily/org job host `OrganizationJobs`; site business calendar `ISiteCalendar` (SiteCalendarService). NET-NEW: the priority seed, the response target and clock columns, and the clock evaluation; there is no business-hours calculator and no SLA code [V grounding_A section 10: not found by SLA, response target].

Decision (ambiguity "whichever applies first"): the clock starts at the earlier of creation (when no approval applies) or Approved (when approval applies); the planner's priority is the clock's value, the requester's urgency is only a suggestion. Decision: targets count wall-clock minutes by default and use the site business calendar when one exists (admin setting per priority); the clock record stores a `rule_type` and `parameters` shape (rule_type days or minutes only) so PEN-01 needs no migration later (Addendum D17). Audit: workorders.clock.started, clock_paused, clock_resumed, clock_stopped, workorders.clock.breached; workorders.priority.updated for the list.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: the real priority is the planner's; the clock runs from that value [V grounding_B1].
- Anil Raman [SME]: priority and asset criticality are different things; do not derive one from the other [V].
- Clock hours versus working hours is [U]; targets are to be set with a practitioner. The admin setting above is the Developer's closest rule.
- Rosalie Thibodeaux [SME]: the clock must stop at the first In progress, not at completion [V].

## Acceptance

### WOM-06-AC1: Clock starts and stops

- **Given** priority Emergency with a 60 minute target and an order that needs no approval
- **When** it is created, and later first moves to In progress
- **Then** the clock starts at creation (or at Approved where approval applies), stops at the first In progress, and each event is audited

### WOM-06-AC2: Hold pauses and resumes

- **Given** a running clock and an order put On hold with a reason
- **When** the hold is released
- **Then** the paused minutes are not counted and the remaining target resumes

### WOM-06-AC3: Breach runs the admin action

- **Given** a target that elapses before the first In progress and a breach action "notify supervisor"
- **When** the clock job runs
- **Then** the supervisor is notified once (no duplicate on re-run), `workorders.clock.breached` is audited and the order shows breached

### WOM-06-AC4: Permissions and tenant isolation (negative)

- **Given** a Technician without work_orders.administer and an organization B user
- **When** the Technician edits a priority target and B requests A's priority list
- **Then** the Technician gets 403 and B gets 404; changing a target does not alter clocks already stopped

### WOM-06-AC5: Phone display

- **Given** a planner or technician on a 320 px phone
- **When** an order with a running clock opens
- **Then** the priority and remaining time show in the first screen without sideways scroll

## Out of scope here

Delivery of breach notices through email and in-app (WOM-33, R3); approval exemptions (WOM-34); other clock rule types (PEN-01, Run 4).

## Open questions

- Clock hours versus working hours per priority: to be set with a practitioner; admin setting default wall-clock.

## Test notes

backend: table of start dates to expected due times using the fake clock. api: 403 and 404. e2e: priority list, clock banner, @phone.
