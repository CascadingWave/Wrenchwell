---
id: MOB-02
title: "Web app on desktop and phone, browser support matrix"
module: "Mobile and offline (MOB)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R7 (R7a red f66cc0f; R7 code commit); full suite 4111 passed (r7_full) with the one stale count fixed and re-run 47/47, frontend 776/776, E2E 168 (e2e_r7_full2 158 plus r7a/r7b/shell-ux1 re-run in full), 0 failed requests on 41 Run 3 pages, initial bundle 599.96 of 600 kB; on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row MOB-02; docs/requirements/modules/cmms-business-requirements-E-mobile-and-offline.md line 12; PR03 1.1"
parent: "MOB-02 (Module E). Evidence SME:MD, RT. Open: matrix to be defined at architecture."
decisions: ["Addendum D16", "BR DE1", "BR DR1", "BR DE9", "BR P8"]
owner-overlap: "MOB-26 technician surface, MOB-25 slow links, UI Standard sections 9 to 11 responsive rules"
screens: ["scr-wom-list", "scr-wom-my-work", "scr-wom-execute", "scr-wrq-queue", "scr-wrq-public-form"]
components: []
---

# MOB-02 - Web app on desktop and phone, browser support matrix

## Requirement

Full source text: "**Web app** for planners, supervisors, storeroom and administrators; the same web app works on a phone. A **browser support matrix** (browsers and minimum versions on iOS, Android and desktop, and which device features such as camera scanning each supports) is **to be defined** at architecture and published with the release"

Deliverables: (1) the browser support matrix document under docs, published with the release; (2) responsive layout rules applied to every S2 screen (request, triage, work order list and detail, technician screens, public form). Permission area: none (no aggregate).

REUSE: phone CSS rules in frontend/src/styles/ww.css (usable at 320 CSS px, tables scroll inside `.ww-tablewrap`, breakpoints 900/480/360), the Playwright `phone` project (Pixel 7, tests tagged `@phone`), `PhoneShell`, the camera scanner (BarcodeDetector with jsQR fallback and typed code) [V grounding_A section 9]. NET-NEW: the matrix document and the unsupported-browser notice.

Decision: the first matrix lists Safari on iOS, Chrome on Android, and Chrome, Edge, Firefox and Safari on desktop at current minus two major versions, with camera scanning marked per browser and "real-device scan matrix owed" recorded (grounding_B2). Decision: layouts are verified at 320 px (stricter than the 360 px in the source seed); 768 px must stay legible for the planner board and queue. Online only; no installable offline app (DR1, DE9).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: gloves and glare; the matrix must list devices she carries, including an older Android with a stock browser, not only flagships [V grounding_B2].
- Marcus Delacroix [SME]: a planner on a tablet at 768 px needs the queue and board legible [V].
- The oldest real device and browser version supported is [U] until real-device checks are done (owed item P4).
- No third-party scripts on public pages (Priya Nair lens) [INF].

## Acceptance

### MOB-02-AC1: Matrix published

- **Given** the release documentation
- **When** a reviewer opens the browser support matrix
- **Then** it lists browsers, minimum versions on iOS, Android and desktop, and for each whether camera scanning works, with the owed real-device checks named

### MOB-02-AC2: S2 screens fit a phone

- **Given** scr-wom-list, scr-wom-my-work, scr-wom-execute, scr-wrq-queue and scr-wrq-public-form
- **When** each opens at 320 px on the Playwright phone project
- **Then** no page scrolls sideways, primary actions are reachable by thumb, and the key flow of each completes

### MOB-02-AC3: Unsupported browser (negative)

- **Given** a browser below the stated minimum
- **When** it opens the app
- **Then** a plain notice lists the minimum versions instead of a blank page, and no data request is made

### MOB-02-AC4: No camera support falls back to typing

- **Given** a device where the matrix says camera scanning is unsupported
- **When** the user opens the asset picker
- **Then** typed entry of the asset code is offered and works

### MOB-02-AC5: Tablet width

- **Given** a planner on a 768 px tablet
- **When** the queue and list open
- **Then** columns and actions stay legible without truncating the status or the primary action

## Out of scope here

Native app and offline (Run 8); WCAG target (recorded N/A, baseline usability only).

## Open questions

- Real-device scan results are owed (matches the as-built P4 owed item).

## Test notes

e2e: `@phone` tagged tests at 320 px for each screen listed; route sweep includes new routes. Structural: no third-party script on the public route.
