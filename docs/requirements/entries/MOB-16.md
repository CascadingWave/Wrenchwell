---
id: MOB-16
title: "Location only on a user action; never tracked in the background"
module: "Mobile and offline (MOB) - privacy"
priority: Should
phase: run8
slice: "WS-D"
status: Deferred
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 36 (MOB-16); Business_Requirements/cmms-business-requirements-H-platform.md line 117 (PLT-63); Business_Requirements MOB-16, PLT-63; Addendum M12; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-16 (Module E), PLT-63 (location and device privacy rule)."
decisions: ["Addendum D42", "R8-39"]
owner-overlap: "MOB-12, MR8-26 (security review of permissions)"
screens: ["scr-mob-myday", "scr-mob-settings", "scr-mob-privacy"]
components: ["location helper", "app.config permissions"]
---

# MOB-16 - Location only on a user action; never tracked in the background

## Requirement

Full source text (MOB-16, cmms-business-requirements-E-mobile-and-offline.md line 36): "Location used only when needed (for example to find nearby work), never tracked in the background without a customer setting; the privacy rule is **PLT-63**. **1a behavior:** browser location only on a user action and only with the browser's permission"

Full source text (PLT-63, cmms-business-requirements-H-platform.md line 117): "**Location and device privacy rule:** location is collected only for a stated purpose, on a user action or when the user opens a feature that needs it, and **never tracked in the background unless the customer turns that setting on** (MOB-16). The user is shown what is collected. Location and device identifiers are kept under the retention engine (PLT-23) with a stated purpose, and are not exported to anyone outside the tenant. In installed mode they never leave the licensee's installation (PLT-04); in hosted mode they are tenant data the operator cannot see by default (PLT-43). This rule has had no legal review"

NET-NEW. Location is requested only when the user taps "Use my location" (for example nearby work), as a one-shot reading with the platform "when in use" permission; the app never requests a background location permission and its manifest declares none (no ACCESS_BACKGROUND_LOCATION, no UIBackgroundModes location). A coordinate is stored only if the user saves it with a record. Ruling R8-39: if the customer enables a tracking setting later it is a new requirement; Run 8 ships none.

Screens: scr-mob-myday, scr-mob-settings, scr-mob-privacy. Round R3, workstream D.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: privacy rule PLT-63: stated purpose, user action, no background tracking.
- Priya Nair [SME]: the manifest is checked by a test so a library cannot add the permission silently.

## Acceptance

### MOB-16-AC1: On action only

- **Given** the app running for a full shift
- **When** location use is audited in a test
- **Then** there are 0 location reads unless the user tapped "Use my location"

### MOB-16-AC2: Manifest check (negative)

- **Given** the generated native manifests
- **When** a test scans them
- **Then** no background location permission or location background mode is present

### MOB-16-AC3: Denied permission

- **Given** the user denies location
- **When** the feature is used
- **Then** the app says "Location is off. Pick a site from the list" and nothing else breaks

## Out of scope here

Customer-setting background tracking (not built).

## Test notes

R3b note (Developer): oneShotLocation policy and the manifest scan are built and green (policy.test). OWED at Gate 5 device validation: the live OS 'when in use' permission prompt (device-tier).

unit: permission scan of app.config output. RNTL: states.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** One-shot location only on a user tap (no read without the tap, exact denied wording); the manifest declares no background location permission or mode.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/location/__tests__/policy.test.ts` (incl. the app.json manifest scan); `mobile/src/screens-tests/privacy-r5.test.tsx` (scr-mob-privacy, c3bc098).
- **Amended or owed by ruling:** Owed real-device check: the OS "when in use" permission prompt.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Deferred (Gate 4, 2026-11-13)

Deferred per K8-100: MOB-16 is a SHOULD and location is in the D43 cut order; expo-location is not a dependency and no "Use my location" control is built, so AC1 and AC3 are not built (AC2 holds only because app.json declares no location permission; the prebuild-generated manifests are not checked). Deferred to a later run with this reason, for Scott's eye - not a silent drop.
