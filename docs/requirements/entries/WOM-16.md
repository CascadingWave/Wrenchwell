---
id: WOM-16
title: "Technician work order view"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 73; Run 3 Architecture Addendum D1, D16"
parent: "WOM-16 (Module A). Depends on WOM-13, WOM-21, WOM-26, WOM-23, WOM-57, WOM-02."
decisions: ["D1", "D7", "D8", "D15", "D16"]
owner-overlap: "WOM-16 owns the layout and first screen; WOM-13 steps, WOM-26 safety panel, WOM-23 photos, WOM-21 parts and WOM-57 notes supply the sections"
screens: ["scr-wom-execute", "scr-wom-my-work"]
components: []
---

# WOM-16 - Technician work order view

## Requirement

Full source row text (Module A line 73): "The technician's work order view shows asset, location, problem, asset history, steps, safety notes, parts and their availability, attachments and a contact."

Screens: scr-wom-execute (technician work screen: checklist, safety panel, time, parts placeholder, photos) opened from scr-wom-my-work. Permission area: `work_orders` view and execute for the assigned technician; the Technician role sees no costs or rates.

REUSE: the asset Timeline contract `ITimelineSource` for asset history (Assets.Contracts/TimelineContracts.cs:9); PhoneShell and scanner components for the phone layout (features/labels/scan.ts); the shared StateBanner and status tracker [V grounding A sections 1, 9]. NET-NEW: the screen and its section data. Parts are the placeholder `work_order_part_line` (D15): the screen shows the line and "availability not tracked yet" never a stock number; real availability arrives with inventory (Run 5).

Decision: the first screen answers where, what is wrong, and is it safe; the safety panel (WOM-26) is shown before the steps.
Decision: asset history shows recent failures first and loads a limited page, so an asset with hundreds of orders does not slow the open.
Decision (RS: roles, disclosure): cost, rate and other people's rates are omitted from the API response for the Technician and Operator roles, not merely hidden.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: gloves, one hand, glare; large targets, the first screen is where, what, safe [V grounding B1].
- Anil Raman [SME]: recent failures first in the asset history [V].
- Priya Nair [SME]: an order outside the technician's sites or not assigned and not in the pick queue answers 404 [INF].
- Colette Landry [SME]: a contact is the requester or planner name and a call link, shown only if the viewer may see it [INF].

## Acceptance

### WOM-16-AC1: All sections on load

- **Given** a technician opens an assigned order
- **When** it loads
- **Then** asset, location, problem, recent asset history, steps, safety notes, parts, attachments and a contact are shown, with the safety panel above the steps

### WOM-16-AC2: Parts placeholder is honest

- **Given** an order with a parts line
- **When** the technician views it
- **Then** the line shows name and quantity and the text that availability is not tracked yet, with no stock figure

### WOM-16-AC3: Access and cost omission (negative)

- **Given** an order not assigned to the technician and not in their pick queue, an order at another site, and an order of organization B
- **When** each is opened by id, and the assigned order's API response is inspected
- **Then** the first shows read-only or 403 per permission, the others answer 404, and no cost, rate or total field is present in the response

### WOM-16-AC4: Large history opens fast

- **Given** an asset with hundreds of past orders
- **When** the view opens
- **Then** only a limited page of recent failures loads first, with a Load more action

### WOM-16-AC5: Phone and slow link

- **Given** a technician on a 320 px phone on a slow link
- **When** the order opens
- **Then** there is no sideways scroll, sections load progressively with skeleton states, targets are at least 44 px, and a failed section shows Retry without blanking the page

## Out of scope here

Part availability from inventory (INV-16, Run 5). Offline cache (Run 8).

## Test notes

backend: DTO omits costs for Technician. api: 404/403. e2e (@phone): layout at 320 px, first-screen content.
