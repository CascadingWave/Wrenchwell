---
id: WOM-11
title: "Qualification warning at assignment (does not block)"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 57; decision D6 (approved as changed); Run 2 entry C-03 and PLT-18"
parent: "WOM-11 (Module A). Requirement: qualification record on each person, warning at assignment, no block in version one. Depends on WOM-09, WOM-27, WOM-28, PLT-18."
decisions: ["D6", "D12"]
owner-overlap: "PLT-18 owns the qualification record; WOM-11 owns the warning at assignment; WOM-28 later depends on it for delegation"
screens: ["scr-wom-assign", "scr-idn-user-detail"]
components: []
---

# WOM-11 - Qualification warning at assignment (does not block)

## Requirement

Full source row text (Module A line 57): "A qualification record on each person (type, number or evidence, expiry). At assignment, warn if the assignee lacks a qualification the work requires. The warning does not block assignment in version one. Technicians can see their own qualifications and get expiry reminders."

Screens: scr-wom-assign (warning shown once per order and assignee) and the existing scr-idn-user-detail (technician sees own qualifications). Permission area: `work_orders.assign`; qualification data is read under `qualifications` view.

REUSE (confirmed): the assignment hook `IQualificationCheck.CheckAssignmentAsync` and `RecordOverrideAsync` (Identity.Contracts/AccessManagementContracts.cs:66-75), audit `qualification.warning_overridden`, endpoint GET /users/{id}/qualifications/assignment-check (Api/Endpoints/IdentityAccessEndpoints.cs:113-114), tables `app.qualification_type` and `app.qualification` [V grounding A section 1]. The expiry reminder is the existing daily job pattern (warranty expiry alert). NET-NEW: the work order requirement of a qualification type (type or step level) and the call from the assign action.

Decision: the warning never blocks in version one; acknowledging it records an override with a reason, audited. The existing event name `qualification.warning_overridden` is kept as built (two segments, Run 1 naming); new Run 3 events written by the assign action use three segments.
Decision: "current" is judged by date in the site's time zone (Site.TimeZone).
Decision: warn once per order and person, not on every reassignment of the same person.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the authorized-employee list is evidence in an audit; qualification edits and warning overrides are audit rows [V grounding B1].
- Rosalie Thibodeaux [SME]: warn once per order, otherwise it becomes noise [V].
- Priya Nair [SME]: the warning reveals a person's qualification state only to those with assign permission at that site [INF].
- The system records; it does not state that anyone is "qualified" in a legal sense [SME].

## Acceptance

### WOM-11-AC1: Expired qualification warns but assigns

- **Given** a work order requiring qualification type Q and a technician whose Q expired yesterday (site date)
- **When** a planner assigns that technician
- **Then** a warning shows naming Q and the expiry, the planner may continue with a reason, assignment proceeds, and `workorders.assignment.assigned` and `qualification.warning_overridden` are written

### WOM-11-AC2: Missing qualification and permission (negative)

- **Given** a technician who never held Q, a user without `work_orders.assign`, and a planner of organization B
- **When** each tries to assign or call the assignment check
- **Then** the first assignment warns (not blocks), the second receives 403, the third 404, and no qualification detail leaks to the unpermitted

### WOM-11-AC3: Technician sees own qualifications and reminders

- **Given** a technician with a qualification expiring within the reminder window
- **When** they open their profile and the window arrives
- **Then** they see their qualifications and expiry dates, and an in-app and email reminder is sent once

### WOM-11-AC4: Warn once per order

- **Given** the same person reassigned to the same order twice
- **When** the second assignment is made
- **Then** no second warning appears; a different assignee with a gap does warn

### WOM-11-AC5: Phone case

- **Given** a planner assigning from a 320 px phone
- **When** the warning appears
- **Then** it is a readable inline panel with a clear Continue with reason action, and a failed save keeps the reason text and shows Retry

## Out of scope here

Blocking assignment (later). Delegation requiring a matching qualification (WOM-28). Qualification scoped to a procedure and revision (CG-23, pack gap).

## Test notes

backend: IQualificationCheck call from assign, once-per-order rule, site-zone date. api: permissions, 404. e2e (@phone): warning panel.
