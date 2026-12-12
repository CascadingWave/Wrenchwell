---
id: WRQ-04
title: "Choose the asset or location by browse, search or QR scan"
module: "Work requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-04; docs/requirements/modules/cmms-business-requirements.md line 30"
parent: "WRQ-04 (Module A). Tags CMP 3/4 (asset QR); SME:RT, AR."
decisions: ["Addendum D3", "BR DC1", "BR DR1", "R-2"]
owner-overlap: "WRQ-02 public scope, WRQ-15 privacy limits, Labels module short codes, MOB-02 camera support matrix"
screens: ["scr-wrq-public-form", "scr-wrq-staff-add"]
components: []
---

# WRQ-04 - Choose the asset or location by browse, search or QR scan

## Requirement

Full source text: "The requester can choose the asset or location by browsing the hierarchy, by search, or by scanning the asset's QR code to pre-fill it."

Screens: the picker on scr-wrq-public-form and scr-wrq-staff-add; the QR landing route `/a/{shortCode}` gains a "Report a problem" action that opens the form pre-filled. Permission area: requests (create); locations/assets view for the signed-in path.

REUSE: Labels module and asset short codes (`{PublicBaseUrl}/a/{shortCode}`), the camera scanner (`BarcodeDetector` with jsQR fallback, typed code always visible), `PhoneShell`, location hierarchy `app.location_node` and `location_closure`, asset search [V grounding_A sections 5 and 9]. Gap: `/a/:code` today requires sign-in (`needs('assets.view')`); the anonymous form needs a scoped public variant. NET-NEW: the picker component, scope filter and the public pre-fill route.

Decision (RS, disclosure): location is required, asset is optional, and the planner can set the asset at triage. On the public route only location labels inside the intake link's scope are listed; an asset is shown only after a QR scan or a typed code in scope; no asset descriptions or counts for out-of-scope locations (R-2). A retired, unknown or other-tenant code answers "not found" and offers location browsing, without saying which case.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Anil Raman [SME]: skipped pickers produce "Misc Equipment" requests; require a location and let the planner fix the asset [V grounding_B2].
- Priya Nair [SME]: a QR on a machine in a locked area must not reveal asset names to someone holding only a lobby link [V].
- Rosalie Thibodeaux [SME]: a typed code must always work when the camera does not [V].
- Real-device scan results are [U] (owed item, MOB-02).

## Acceptance

### WRQ-04-AC1: QR scan pre-fills

- **Given** an asset QR code in scope of the link
- **When** the requester scans it and taps "Report a problem"
- **Then** the form opens with the asset and its location pre-filled and the tree not needed

### WRQ-04-AC2: Browse within scope (negative)

- **Given** an intake link scoped to Building 2
- **When** an anonymous visitor browses the hierarchy, or posts a location id outside the scope
- **Then** only in-scope location labels are listed, and the out-of-scope post is refused with nothing stored

### WRQ-04-AC3: Unknown or retired code

- **Given** a short code of a retired asset, and one belonging to organization B
- **When** each is scanned
- **Then** both show the same "not found" message with location browsing offered, and neither reveals the asset or tenant

### WRQ-04-AC4: Search by name or tag

- **Given** a signed-in requester with scope to site 1
- **When** they search an asset tag
- **Then** only assets in their site scope match

### WRQ-04-AC5: Phone camera and typed fallback

- **Given** a 320 px phone, once with camera permission denied
- **When** the requester opens the scan control
- **Then** the typed code field stays on screen and works, and the page does not scroll sideways

## Out of scope here

Real-device camera matrix (owed, MOB-02); duplicate counts (WRQ-15).

## Open questions

- None beyond R-2 (conservative lean applied).

## Test notes

api: scope refusal and generic not-found. e2e: scan prefill with a fixture code and typed fallback, @phone. Isolation: short-code lookup across tenants.
