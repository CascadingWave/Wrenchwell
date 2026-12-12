---
id: PLN-07
title: "My day (technician, phone first, online)"
module: "Planning (PLN)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-07; W/grounding_B2.md section 1 PLN-07; Module B PLN-07 (1a online, 1b offline)"
parent: "PLN-07 (Module B). Round R6."
decisions: ["Addendum D18", "Addendum D24", "Addendum D4"]
owner-overlap: "WOM my-work list (scr-wom-my-work), PLN-10 (notices), PLN-01 (what the planner scheduled)"
screens: ["scr-pln-myday"]
components: []
---

# PLN-07 - My day (technician, phone first, online)

## Requirement

Full source text: "Mobile 'My day' list in location or time order. 1a: loads in a web browser, online, in location or time order. 1b: stays available offline". The phase file says "available offline"; Module B says 1a is online only. Follow Module B: online only in Run 4, no offline sync.

Screen: scr-pln-myday (320 px phone first). Permission area: scheduling.view limited to the technician's own assigned orders, plus work_orders.execute to act on them.

REUSE: the Run 3 My work list (frontend features/work-orders my-work, scr-wom-my-work), assignment (Modules.Work WorkOrderAssignments.cs), site date (`WorkOrderNotices.SiteDateAsync`), saved person preferences (Identity person_preference) for the remembered order toggle [V grounding_A sections 3, 4]. NET-NEW: the My day ordering by site-local scheduled start with PM orders inside their lead time, the location grouping toggle, a lazy route.

Decision: today's (site-local) assigned orders plus overdue assigned orders; order toggle time or location, remembered per person. PM orders appear only inside their lead time so a technician is not flooded (PMS-10). On-hold orders are dimmed. A connection loss shows a "connection lost, reload" message and never presents stale data as current. Mixed-zone sites name the zone on each time. No audit rows (reads). Card copy avoids the words offline, PDF, push and later release.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: one list, big tap targets, no planner screens [V grounding_B2].
- Edge cases [INF]: order reassigned away mid-day disappears on refresh with a notice; empty day state; a shift across midnight; the technician never sees another person's orders (404 for those ids).

## Acceptance

### PLN-07-AC1: Time order

- **Given** a technician with three orders in three buildings
- **When** they open My day in time order
- **Then** the orders are in site-local start order with the zone named

### PLN-07-AC2: Location order is remembered

- **Given** the same technician
- **When** they switch to location order and reload
- **Then** orders are grouped by building and floor and the choice is remembered

### PLN-07-AC3: Reassigned away

- **Given** an order reassigned to someone else during the day
- **When** the technician refreshes
- **Then** it is gone and a notice says it was reassigned

### PLN-07-AC4: Only own orders (negative)

- **Given** a technician and another technician's order id
- **When** they request it through the My day API
- **Then** the answer is 404, and a request from another organization is also 404

### PLN-07-AC5: Phone layout and connection loss

- **Given** a 320 px viewport and a lost connection
- **When** My day is open
- **Then** cards fit without horizontal scroll with large tap targets, and the page shows a reload message rather than stale data

## Out of scope here

Offline operation (1b); push notifications.

## Open questions

- None beyond the 1b offline scope already ruled.

## Test notes

backend: query ordering and lead-time filter. api: 404 for others' orders. e2e: @phone at 320 px.

## Resolution (Run 4)

- Evidence: Run 4 round R6b (backend, frontend; the R6b commit) on branch feature/20261104-wrenchwell-run4. My day (extends the Run 3 /work/my page): today's and overdue assigned orders in site-local time order with the zone, location order remembered per person, PM orders only inside their lead window, on-hold dimmed, reassigned-away notice on refresh, connection loss shows 'Not up to date' and never stale rows, phone first at 320 px; technicians see own orders only (404 otherwise). Tests: MyDayPrintTests (PLN07_*); vitest myday-r6b; E2E run4-r6b (desktop and 320 px).
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
