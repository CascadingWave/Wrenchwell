---
id: WOM-07
title: "Planned or unplanned, and broke into the scheduled week (seam only)"
module: "Work Orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 53; grounding_B1 WOM-07; Architecture Addendum Run 3 D1"
parent: "WOM-01 (work order create) and WOM-45 (generated = planned)"
decisions: ["D1", "D19", "R-12"]
owner-overlap: "Module B (scheduling) owns the schedule freeze point; this row owns the stored fields and the override log"
screens: ["scr-wom-add", "scr-wom-detail", "scr-wom-list"]
components: []
---

# WOM-07 - Planned or unplanned, and broke into the scheduled week (seam only)

## Requirement

Each work order records whether it is planned work or unplanned work, and whether it broke into the scheduled week, so reactive and planned percentages never have to be guessed from priority. "Broke into the scheduled week" is derived, not typed: an order created or added after that week's schedule is frozen counts as broke in, and a planner can override with a logged reason. Scope in Run 3 is the seam only: NET-NEW nullable columns on work_order (`planned_work` boolean, `broke_into_week` nullable boolean, `broke_in_override_reason` text, `broke_in_overridden_by`) and the UI display. The freeze point is defined by Module B (Run 4), so in Run 3 `broke_into_week` stays null ("not evaluated") and the derivation arrives with Module B. A generated order (WOM-45) is planned work = yes. UI wording: "planned work" for the flag, "Planned" stays the status name (grounding_B1 section 4).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: planned and reactive percentages are only trustworthy if the flag is set by a rule, not by priority; priority is a suggestion from the requester [V grounding_B1 WOM-07].
- Anil Raman [SME]: a null "not evaluated" value must be reported as unknown, never counted as unplanned [INF].
- Walter Fontaine [SME]: an override of the derived flag is a judgement call and needs a reason and the person who made it, kept in the audit trail [INF].
- Whether "the scheduled week" is calendar week or the site's schedule week is [U]; decided with Module B.
- REUSE: audit writer (`backend/src/Wrenchwell.Modules.Audit/AuditWriter.cs`); NET-NEW: columns, the field on the add and detail screens.

## Acceptance

### WOM-07-AC1: Planned work flag recorded on create

- **Given** a planner on scr-wom-add with permission work_orders.create
- **When** they choose planned work "Yes" (or "No") and save
- **Then** the order stores the flag, scr-wom-detail shows "Planned work: Yes" (the status word Planned is not used for the flag), and one audit event `workorders.workorder.created` carries the flag

### WOM-07-AC2: Generated order is planned (seam)

- **Given** an order whose `generated` flag is true (WOM-45)
- **When** it is read for reporting
- **Then** planned work is Yes and the planner cannot set it to No on scr-wom-add or scr-wom-detail

### WOM-07-AC3: Broke-in derivation is not evaluated in Run 3

- **Given** Module B is not installed (no freeze point defined)
- **When** any order is created or listed
- **Then** `broke_into_week` is null, the screen shows "Not evaluated" (never "No"), and no report counts null as reactive

### WOM-07-AC4: Override needs permission and reason, and is audited

- **Given** an order whose broke-in value is set and a user without work_orders.edit, and a planner with it
- **When** each attempts an override, the planner with an empty reason and then with a reason
- **Then** the first gets 403, the planner is refused without a reason (inline error on the reason field), and with a reason the value changes and `workorders.workorder.broke_in_overridden` records old value, new value, reason and user

### WOM-07-AC5: Tenant and site scope; phone

- **Given** an order in organization B or at a site outside the viewer's sites
- **When** the flag is requested or overridden
- **Then** the answer is 404 with no hint, and on a 320 px phone the flag control on scr-wom-add is a single labelled choice with a large target and no horizontal scroll

## Out of scope here

Deriving broke-in from the freeze point (Module B, Run 4), percentages in reports (Module G). Seam-only scope per grounding_B1 section 3 item 12 and Addendum D1.

## Open questions

- Calendar week or site schedule week for the freeze point: decided with Module B. Clock hours versus working hours is not part of this row.

## Test notes

backend: column defaults, override audit, generated implies planned. api: permission 403, 404 across tenants and sites. e2e: add with flag, override with reason. Isolation suite: no new table, so only column checks.
