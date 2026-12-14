---
id: MOB-12
title: "QR and barcode scan offline with typed fallback; scan payloads are untrusted text"
module: "Mobile and offline (MOB) - device features"
priority: Must
phase: run8
slice: "WS-D"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 32 (MOB-12); Addendum 5.6, D21, M12; grounding section 5 (/scan/resolve, /inventory/scan/resolve REUSE); docs/scanning-verification.md; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-12 (Module E). 1a: browser camera online with typed entry."
decisions: ["Addendum D21", "R8-36"]
owner-overlap: "MR8-22 (deep links, payload handling review), MOB-04, MR8-19"
screens: ["scr-mob-scan"]
components: ["parseScanPayload (pure)", "offline code index", "expo-camera barcode"]
---

# MOB-12 - QR and barcode scan offline with typed fallback; scan payloads are untrusted text

## Requirement

Full source text (MOB-12, cmms-business-requirements-E-mobile-and-offline.md line 32): "QR and barcode scanning for assets, parts, work orders and labels, working offline in the app. **1a behavior:** scanning through the browser camera while online, within the browser support matrix (MOB-02); typed entry is always available as a fallback"

REUSE: `GET /scan/resolve` and `/inventory/scan/resolve` online, label formats from AST-24. NET-NEW: `parseScanPayload` (pure TypeScript) caps the payload at 2048 characters, normalises, matches known label formats (asset, part, work order, location) with strict patterns, and resolves offline from a local code index rebuilt at each download, online through the resolve routes. It never opens a URL, never executes content, never navigates from payload text. A failed or unknown scan says what to do next, and typed entry is ALWAYS present. Ruling R8-36: repeated reads of the same code within 1.5 seconds are ignored (debounce).

Screens: scr-mob-scan. Round R3, workstream D.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a scuffed label must not trap me; typed code is one tap away.
- Priya Nair [SME]: a QR code is attacker-controlled text; it is parsed, never obeyed.
- Gwendolyn Hebert [SME]: part labels scan in the cage with no signal.

## Acceptance

### MOB-12-AC1: Offline scan resolves

- **Given** a downloaded asset P-1042 and the device offline
- **When** its label is scanned
- **Then** the asset opens from the local index without a network call

### MOB-12-AC2: Hostile payload (negative)

- **Given** payloads: a URL "https://evil.example/x", 5 000 characters of text, and "wrenchwell://wo/not-a-uuid"
- **When** each is scanned
- **Then** none opens anything or navigates; each shows "Not a Wrenchwell label. Type the code or pick from the list", and the 5 000 character payload is cut at 2048 before matching

### MOB-12-AC3: Typed fallback always

- **Given** a camera permission denied
- **When** the scan screen opens
- **Then** the typed code field is shown with the same result path

### MOB-12-AC4: Unknown code

- **Given** a well-formed asset code not in the local index while offline
- **When** it is scanned
- **Then** the screen reads "Not downloaded. Connect to look it up or pick from your list" and creates nothing

## Out of scope here

Deep link router (MR8-22).

## Test notes

R3b note (Developer): parser, offline index, debounce and the scan screen (typed fallback always present; hostile payloads refused; offline resolve) are built and green (parse.test, scan-screen.test). OWED at Gate 5: the native camera barcode surface (the typed path is the guarantee and is proven).

unit (mobile): parseScanPayload table incl. hostile cases. RNTL: fallback. owed device check: printed labels.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Scan parser with disk-grounded grammars (length cap 2048 before matching; the two printed-label URL forms yield their code as text, any other URL is unknown; hostile payloads refused and never obeyed), offline code index, 1.5 s debounce, scan screen with the typed fallback always present.
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/scan/__tests__/parse.test.ts`, `mobile/src/screens-tests/scan-screen.test.tsx`.
- **Amended or owed by ruling:** K8-34: the spec's "WW" asset shape was the badge format; grammars follow disk. Review fix #3: only a work order routes to a mobile detail screen; a resolved asset, part or location is named, not pushed to a dead route. Owed real-device check: camera scan of printed labels.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC1 PROVEN-LIVE (typed path) + DEVICE-OWED (real camera decode): w5b-asset-scan.spec.ts W5b-1b - offline, Scan resolves the typed code from the local index to the Asset screen with no lookup call; w5b-scan-camera.spec.ts W5b-1c shows the camera view (fake camera) - w5bdev/final-A.run1.log, final-A.run2.log, asset-scan+camera.3.log. A real label scanned by a phone camera is owed.
- NOT-PROVEN AC2: no live spec feeds the hostile payloads (URL, 5 000 characters, wrenchwell://wo/not-a-uuid) and checks "Not a Wrenchwell label..." and the 2048 cut (scan-fallback.spec.ts never run; Jest only).
- NOT-PROVEN AC3: no live spec opens Scan with the camera permission DENIED (W5b-1c shows the typed field with the camera granted; scan-fallback.spec.ts never run).
- NOT-PROVEN AC4: no live spec enters an unknown well-formed code offline and checks "Not downloaded. Connect to look it up or pick from your list" with nothing created.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Owner's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log.

- MOB-12-AC1: w5b-asset-scan.spec.ts "W5b-1b MOB-12-AC1: offline, Scan resolves a typed AST-000005 from the local index to the Asset screen" passed [49/96]; the camera view (fake camera) in w5b-scan-camera.spec.ts W5b-1c [95/96] - **verified live**; a real label decoded by a phone camera - **resolved, device-owed: native camera decode**.
- MOB-12-AC2: w6e1-scan.spec.ts "E1-06..08 MOB-12-AC2/AC3/AC4: camera refused, typed fallback, hostile payloads and an unknown code - offline" passed [96/96]; scan-fallback.spec.ts "an unknown code says what to do next and a hostile payload is never obeyed" passed [15/96] - **verified live**.
- MOB-12-AC3: the same E1-06..08 [96/96] (camera permission refused -> the typed field, same result path); scan-fallback.spec.ts "the typed code field is the fallback and a downloaded code resolves" [14/96] - **verified live**.
- MOB-12-AC4: the same E1-06..08 [96/96] (unknown well-formed code offline -> "Not downloaded. Connect to look it up or pick from your list", nothing created) - **verified live**.
