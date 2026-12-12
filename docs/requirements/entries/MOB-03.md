---
id: MOB-03
title: "Requesters need no app: link or QR opens a web form"
module: "Mobile and offline (MOB)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row MOB-03; docs/requirements/modules/cmms-business-requirements-E-mobile-and-offline.md line 13; PR03 1.1"
parent: "MOB-03 (Module E). Tags CMP 4/4; SME:RT."
decisions: ["Addendum D3", "Addendum D16", "BR DE1", "BR D3"]
owner-overlap: "WRQ-02 form, WRQ-12 link switch, WRQ-04 picker, Labels module QR printing"
screens: ["scr-wrq-public-form", "scr-wrq-intake-admin", "scr-wrq-public-confirm"]
components: []
---

# MOB-03 - Requesters need no app: link or QR opens a web form

## Requirement

Full source text: "**Requesters need no app**: a link or QR code opens a web form (WRQ-02)"

Screens: scr-wrq-public-form, scr-wrq-public-confirm; the QR is shown and printed from scr-wrq-intake-admin. Permission area: requests (administer to print the QR; the form is public).

REUSE: QRCoder 1.8.1 (backend, licence register entries exist) and `Wrenchwell.Modules.Labels` for a printable sheet; the shared Angular app with a public route group outside the staff shell (like `labelTopRoutes` with BareShell); `PhoneShell` patterns [V grounding_A sections 8 and 9]. NET-NEW: the public route `/r/{token}`, the intake QR payload and print sheet, the neutral unavailable page.

Decision: the form does not depend on cookies or local storage (a camera app mini-browser may drop them); the signed token in the URL path plus server-side per-submission state carry the flow. No third-party scripts or assets on the public page (no referrer leak of the token). No tenant data is fetched before submit beyond in-scope location labels. First-load payload is kept small: the shared app only, no extra large libraries. When the link is switched off the page shows a neutral "reporting is not available here" message. Audit: requests.intakelink.qr_printed.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: the camera app opens the link in a mini-browser without cookies; the form must still work [V grounding_B2].
- Priya Nair [SME]: no third-party scripts so the token cannot leak by referrer [V].
- A concrete page budget in kilobytes is [U]; measured in the first build and recorded.
- Printed QR codes outlive rotation decisions; see WRQ-12 R-4 [INF].

## Acceptance

### MOB-03-AC1: Scan opens the form without install or sign-in

- **Given** the QR printed from scr-wrq-intake-admin for an enabled link
- **When** a phone camera scans it
- **Then** the intake form opens in the browser with no sign-in and no app install

### MOB-03-AC2: Switched-off link (negative)

- **Given** a link that is switched off, expired or rotated
- **When** the QR is scanned
- **Then** a neutral "reporting is not available here" page shows, no form is served, and nothing reveals the site or tenant

### MOB-03-AC3: Print needs permission

- **Given** a user without requests.administer and an organization B administrator
- **When** each requests the QR print sheet of A's link
- **Then** the first gets 403 and B gets 404, and the print by an administrator is audited

### MOB-03-AC4: No cookies, small payload

- **Given** a 320 px phone browser with cookies and local storage blocked, on a slow link
- **When** the form loads and a request is submitted
- **Then** it works without stored state, shows a skeleton rather than a blocking spinner, and no third-party host is contacted

### MOB-03-AC5: Phone layout

- **Given** a 320 px phone
- **When** the form and confirmation render
- **Then** there is no sideways scroll, fields stack in one column, and the reference code is large and copyable

## Out of scope here

Native requester app (not planned); offline submission (Run 8).

## Open questions

- Page budget figure: measured in the first build.

## Test notes

e2e: QR payload resolves to the form (@phone), cookies blocked context. structural: no external host on the public bundle. api: 403, 404 on print.
