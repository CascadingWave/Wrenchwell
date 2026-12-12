---
id: WOM-39
title: "QR code on each work order that opens it in the web app"
module: "Work Orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 112; grounding_B1 WOM-39 and section 3 item 9; Architecture Addendum Run 3 D19"
parent: "WOM-02 (work order identity), MOB-02 (web app in 1a)"
decisions: ["D19", "D16"]
owner-overlap: "Labels module owns QR rendering; sign-in and permissions own access"
screens: ["scr-wom-print", "scr-wom-detail", "scr-wom-execute"]
components: []
---

# WOM-39 - QR code on each work order that opens it in the web app

## Requirement

Each work order shows a QR code on its printout (scr-wom-print) and on the detail screen (scr-wom-detail). The code is a deep link to the web app route of that order, because 1a is a web app and the native app is 1b (grounding_B1 section 3 item 9; the app link comes in 1b). The code carries an opaque id, not the human number and no data. If the viewer is not signed in, sign-in happens first and the app returns to the order. Without permission, access is refused without disclosing content. REUSE: QRCoder renderer `backend/src/Wrenchwell.Modules.Labels/CodeRenderer.cs`; the scanner `frontend/src/app/features/labels/scanner.ts` and scan screen (route resolution from a scanned code) and the sign-in return-route behaviour. NET-NEW: the work order deep link route and the print placement.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: the QR must carry an opaque id, never a guessable number or sensitive data; scanning grants nothing, the normal permission check applies [V grounding_B1 WOM-39].
- Rosalie Thibodeaux [SME]: scanning a printed order that is already Closed shows its status first, so nobody works from an old sheet [V grounding_B1 WOM-39].
- A scan from the phone camera app opens the browser; from the in-app scanner it resolves in place [INF].
- Camera needs https or localhost [V grounding_A scanner note]; real device scan is human-owed.

## Acceptance

### WOM-39-AC1: QR present and deep link works

- **Given** a work order with permission to view for a signed-in technician
- **When** the order is printed or shown and the code is scanned
- **Then** a QR is present, and opening it lands on that order's route in the web app

### WOM-39-AC2: Opaque id

- **Given** the decoded QR text
- **When** inspected
- **Then** it is the application URL plus an opaque identifier, containing no work order number, title, asset name or tenant name

### WOM-39-AC3: No permission or other tenant (negative)

- **Given** a user without work_orders.view, a user restricted to another site, and a user of organization B
- **When** each opens the link after signing in
- **Then** the first gets a refusal page with no content, the others get "not found" with no hint, and the refusal is audited as `workorders.workorder.access_refused`

### WOM-39-AC4: Signed-out scan returns to the order

- **Given** a signed-out technician on a phone
- **When** they open the link, sign in, and complete any second factor
- **Then** they land on the order, not on the home page

### WOM-39-AC5: Closed order shows status first

- **Given** an order in status Closed or Cancelled
- **When** the code is opened
- **Then** the first element on screen is the status banner, and execute actions are not offered

## Out of scope here

Native app link (1b), QR for assets (exists in labels), offline resolution.

## Open questions

- None.

## Test notes

backend: opaque id, access check. api: 403/404. e2e: link with return-after-sign-in on the phone project. Real camera scan human-owed.
