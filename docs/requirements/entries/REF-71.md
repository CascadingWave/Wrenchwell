---
id: REF-71
title: "Quick add from a phone browser (online)"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-71; grounding G5 (REF-71); Run 14 Addendum RR28, RR6"
tag: PARTIAL
decisions: ["RR28", "RR6", "RR5", "RR11", "P8", "PD16"]
owner-overlap: "REF-09/10 (transaction posting, R1/R2), REF-15 (cylinders, R2), REF-23 (result in the response, R3), AST-24 (QR scan), INV-08, REF-72 (offline half), REF-73 (verbs)"
screens: ["Quick add (lazy route /refrigerant/add/:code, phone shell)"]
components: ["features/refrigerant routes and QuickAddPage", "GET /refrigerant/appliances/{id}/quick-add", "R2 posting route (reused)", "core/strings/refrigerant.ts"]
---

# REF-71 - Quick add from a phone browser (online)

## Requirement

Scan the appliance QR (AST-24); scan or pick the cylinder; enter pounds and ounces; choose the reason; save. The result (REF-23) shows at once. The fewest fields and a large number pad suit gloves. The tap target is set with a practitioner. The flow works on a phone in a browser with no installed app; the screen shows "exceeds", "does not exceed" or "unknown" after save.

Priority (F5 file): Should (Pack-1). Source: AST-24; INV-08; P8; PD16; SME:CL. Open question: Taps and fields (Q14, owed to a technician).

## Grounding

Tag: PARTIAL. The scan shell and the idempotent create are reused; the quick add screen and a small context read are new.

- Phone shell and scan: `frontend/src/app/features/labels/labels.routes.ts:11-28` (`/assets/scan`, `/a/:code` under `PhoneShell`, guard `needs('assets.view')`), `scan.ts:127 ScanPage`, camera `scanner.ts CodeScanner`, resolver `Modules.Labels/LabelService.cs:196 ResolveAsync`; part and bin QR `/p/<code>` (`app.routes.ts:44`).
- Create idempotency `RequiresOperationId().ReplayCreatedAsOk()` (`PackRecordEndpoints.cs:25`, `Pipeline.cs:555-582`); driver-style routes under `checklists.execute` (`FleetEndpoints.cs:49-67`).
- F5-REF-71-1: the cylinder pick depends on the R2 cylinder service (no cylinder entity existed at base); quick add must call the same posting service as every other path. F5-REF-71-2: Technician has `assets.view` for scan (`TenantProvisioning.cs:60`); a post needs `refrigerant.create` (REF-73); do not widen `pack_records.create` (FL8 precedent). F5-REF-71-3: the result must be in the post response (R3 returns the calculation view). F5-REF-71-4: initial bundle budget 600 kB, Run 13 ended at 599.98 kB (`dev_status.md:677`); quick add is its own lazy chunk with its own routes file and a strings file.
- RR6: no appliance, no addition: a minimal inline appliance (name, location, type) flagged incomplete is offered by the same screen when the scan finds no appliance; recording is never blocked.

## Design

- Route `/refrigerant/add/:code` (lazy, guard `needs('refrigerant.create')`), reachable from the scan page when the scanned code resolves to a refrigerant appliance, and from a menu entry "Add refrigerant". Steps on one screen: appliance chip (from the code), cylinder (pick from open cylinders at the site, or "no cylinder" with a reason), pounds and ounces on a large number pad (ounces 0 to 15.9; stored exact, `1 lb 4 oz = 1.2500`), reason chips (R2 content list), Save.
- Read: `GET /refrigerant/appliances/{id}/quick-add` (`refrigerant.create` at the appliance site) returns appliance name, location, refrigerant type, full charge or "unknown", last result state, open cylinders for the site, reason list, site-local today. Unknown, other-organization or out-of-site appliance: 404, same body.
- Write: the R2 posting route with `RequiresOperationId().ReplayCreatedAsOk()` and a client UUID; the response carries the calculation view. The screen shows "exceeds", "does not exceed" or "unknown" with the rate and a "formula" link (REF-67); never the word "compliant". "Needs review" and "not required" are shown with their reason codes.
- Exceedance: created once by the posting service in the person's request (RR11); quick add only shows "a repair review was started" with a link when the response says so.
- Offline: when the device is offline the screen shows "You are offline; use the app to queue" (web is online only); the offline half is REF-72.
- Accessibility: tap targets and field count are provisional, set with a technician (Q14); labels are plain; no color-only state. No camera permission is requested until Scan is tapped.
- Audit: the posting service writes its events; the context read writes none. RS: roles (Technician baseline), isolation, no second write path.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Technician on a rooftop [SME:CL, INF]: gloves, sun, one bar of signal; the pad must be large and the pounds and ounces separate so I do not do arithmetic.
- Refrigerant coordinator [SME:CL, INF, U]: the result must show on the spot so the technician knows to call me before leaving the site.

## Acceptance

### REF-71-AC1: scan, pick, enter, save, see the result (source acceptance, F5 worked example)
- **Given** Maria Ortega (Technician baseline) on a phone browser at Plant 1, appliance RTU-4 (full charge 120.000 lb, 90 days since its last addition, illustrative parameter set limit 10), and cylinder CYL-0031 open
- **When** she scans the appliance QR, picks CYL-0031, enters 18 lb 0 oz, picks reason "leak service" and taps Save
- **Then** one transaction of 18.0000 lb is stored with her as the poster, the screen shows "exceeds" with rate 60.83 (display) and a formula link, and no installed app was needed

### REF-71-AC2: unknown full charge shows unknown, not zero
- **Given** appliance RTU-7 with blank full charge
- **When** Maria saves 2 lb 8 oz
- **Then** the saved result reads "unknown" (reason: full charge not set), the transaction is stored (recording is never blocked), and the data-quality list gains `missing_full_charge` once

### REF-71-AC3: no refrigerant permission (negative)
- **Given** Omar Haddad on Operator and Driver
- **When** he opens `/refrigerant/add/RTU4` and calls the context route
- **Then** the route guard sends him to "ask your supervisor", the context read is 403, and the menu entry is absent

### REF-71-AC4: replay and double tap
- **Given** the Save request with one `X-Client-Operation-Id` and client UUID
- **When** the request is sent five times (double tap, retry after a dropped connection)
- **Then** one transaction, one calculation result, at most one exceedance record, one clock chain and one work order exist, and all five answers carry the first body

### REF-71-AC5: no appliance found (RR6)
- **Given** a QR that resolves to the equipment asset with no appliance child
- **When** Maria uses the inline "new appliance" step with name, location and type, then saves 4 lb 0 oz
- **Then** an appliance flagged incomplete is created through the R1 minimal path, the addition is stored, the result reads "unknown", and no step is blocked

### REF-71-AC6: isolation with negative control
- **Given** RTU-4 in Alpha Plant 1, a Bravo technician and an Alpha technician at Plant 2 only
- **When** each calls the context read and the posting route for RTU-4
- **Then** both get 404 with the unknown-id body and no appliance data in the response; NC1 (Plant 1 technician, 200) and NC2 (Plant 1 technician posts, 201)

### REF-71-AC7: bundle and string rules (structural)
- **Given** the production build
- **When** the bundle check and the strings scan run
- **Then** quick add is in its own lazy chunk, the initial bundle stays at or below 600 kB, and `core/strings/refrigerant.ts` contains no "compliant" or "certified"

## Deferred

Tap and field counts final (Q14, owed to a technician); native camera and offline entry (REF-72); cylinder scan by barcode if the R2 cylinder code format is not a QR.
