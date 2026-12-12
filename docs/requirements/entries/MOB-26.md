---
id: MOB-26
title: "Technician web app is the first-release technician surface"
module: "Mobile (MOB)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R4 (tests a2464f0, c1d3fb6; code 424a445, b4f370e, 8ed3041, R4 close commit); integration Run3 943/943, E2E run3-r4a, run3-r4b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 56; decisions P8, DE1; PR03 1.1; Run 3 Architecture Addendum D16"
parent: "MOB-26 (Module E). Depends on MOB-02, WOM-16, the narrated demo."
decisions: ["P8", "DE1", "D12", "D16", "R-12"]
owner-overlap: "MOB-26 owns the technician route group and menu; MOB-02 owns the web app requirement and browser matrix; WOM-16 owns the work order content"
screens: ["scr-wom-my-work", "scr-wom-execute", "scr-wom-closeout"]
components: []
---

# MOB-26 - Technician web app is the first-release technician surface

## Requirement

Full source row text (Module E line 56): "**The technician web app is the first-release technician surface (1a):** designed for phone-sized screens and usable for browser checks and demos where no device is available. The native app (MOB-01, 1b) is the **later** target; both use the same API and data model, and the architecture shares what it can. (The earlier wording made the web build a side target of a native-first app; P8 reverses that. MOB-02 owns the web app requirement itself)"

Screens: scr-wom-my-work (assigned work and the unassigned queue the person may pick from), scr-wom-execute and scr-wom-closeout, all laid out for phones. Permission area: `work_orders` for the Technician role; the menu hides planning, rules, cost and rate screens.

REUSE: Playwright `phone` project (Pixel 7, `@phone` tag) in frontend/playwright.config.ts, ww.css phone rules (usable at 320 px, tables scroll inside `.ww-tablewrap`), `PhoneShell` (features/labels/scan.ts), `MENU` with per-item `permission` in shell/menu.ts (the group union must be widened for Work orders) [V grounding A section 9]. NET-NEW: the My work route group and screens. No new aggregate.

Decision: the same routes render at desktop width, so a demo on a laptop does not reveal a mobile-only layout.
Decision: touch targets are at least 44 px (MOB-15 treated as in scope although the phase file tags it 1b, R-12).
Decision (RS: roles, disclosure): Technician and Operator see no cost, rate, rules or other people's rates in menus, routes or API responses.
Decision: online only; no installable offline app, no service worker (Run 8).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: one-handed glove use; large rows and targets [V grounding B2].
- Raymond Guidry [SME]: the narrated demo shows the technician flow on a phone-sized viewport and the same app on a laptop [V].
- Priya Nair [SME]: a Technician must never reach planning screens by typing a URL; guards and the server both refuse [INF].
- The browser support matrix is owned by MOB-02; real-device scan testing remains owed [V].

## Acceptance

### MOB-26-AC1: My work shows only permitted work

- **Given** a signed-in Technician on a 360 px screen with two assigned orders and an unassigned queue at their site
- **When** they open My work
- **Then** they see only their assigned orders and the unassigned orders they may pick, as large rows, and none of another technician's work

### MOB-26-AC2: Planning and cost screens are out of reach (negative)

- **Given** the Technician role, and a user of organization B
- **When** the Technician looks at the menu and types the URL of a rules, cost or rate screen, and organization B requests one of the technician's orders by id
- **Then** the menu shows none of them, the route redirects to the denied page, a forced API call returns 403 with no cost or rate fields anywhere, and organization B receives 404

### MOB-26-AC3: 320 px and slow link

- **Given** a Technician on a 320 px phone on a slow link
- **When** they open My work, open an order and start the closeout
- **Then** there is no sideways scroll, targets are at least 44 px, content loads with skeleton states, and a failed load shows Retry on the failed section only

### MOB-26-AC4: Same routes at desktop width

- **Given** the narrated demo on a laptop
- **When** the technician flow runs at desktop width and at phone width
- **Then** both render from the same routes, and the demo has a step shown on a phone-sized viewport

### MOB-26-AC5: Audit of the technician actions

- **Given** a Technician who picks an order and marks it Completed from the phone
- **When** each action is saved
- **Then** the actions are audited under their work order events (`workorders.assignment.picked`, `workorders.workorder.completed`) with the Technician as actor

## Out of scope here

Native app (MOB-01, 1b). Offline use, service worker, push (Run 8). Browser support matrix document (MOB-02).

## Test notes

e2e (@phone): My work, order, closeout flows at 320 and 360 px. unit: menu items per role in menu.spec.ts. api: field omission for Technician. demo: phone viewport step.
