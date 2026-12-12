---
id: MOB-01
title: "Native technician app: React Native project, shell and Expo web test target"
module: "Mobile and offline (MOB)"
priority: Must
phase: run8
slice: "WS-A"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 11 (MOB-01); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-01 (Module E). Foundation for every other Run 8 entry. MOB-26 (web first) informs the shared API client."
decisions: ["Addendum D1", "Addendum D6", "Addendum D23", "Addendum D30", "Addendum D40", "R8-01"]
owner-overlap: "MR8-01 (currency check), MR8-02 (API client), MOB-15 (usability baseline), MR8-25 (web export and Playwright)"
screens: ["scr-mob-signin", "scr-mob-myday"]
components: ["mobile/package.json", "mobile/app.config.ts", "src/screens (expo-router)", "jest.config.ts"]
---

# MOB-01 - Native technician app: React Native project, shell and Expo web test target

## Requirement

Full source text (MOB-01, cmms-business-requirements-E-mobile-and-offline.md line 11): "A **native technician app** for phones and tablets (iOS and Android). **1a behavior:** technicians use the responsive web app (MOB-02) on a phone browser"

Create /mobile as a fully independent npm project (own package.json, lock file, node_modules, no workspace link to frontend/ or backend/), Expo SDK 58 / React Native 0.88 unless MR8-01 finds otherwise, TypeScript strict, Jest plus React Native Testing Library, expo-router, tokens re-expressed from the UI Standard. NET-NEW: /mobile does not exist on main aa4bbb2 (grounding section 1). REUSE: `scripts/serve-static.mjs` serves the `expo export --platform web` output same-origin with `/api` proxied (grounding section 9; D23). The web target is a test target only and says so on screen (D30). Ruling R8-01: package versions are pinned exactly (no ^ or ~).

Screens: scr-mob-signin, scr-mob-myday. Round R1, workstream A.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: the first screen she needs is "my day"; the shell must open to it after unlock, not to a menu.
- Priya Nair [SME]: nothing in the shell may call a host other than the configured API base (PLT-04 installed mode).

## Acceptance

### MOB-01-AC1: Independent project, pinned versions

- **Given** a clean checkout
- **When** `npm ci` then `npm test` is run inside /mobile only
- **Then** it installs with no link to another package.json, Jest passes, and every dependency in package.json is an exact version (no ^ or ~)

### MOB-01-AC2: Web target renders at phone width

- **Given** the web export served by serve-static with /api proxied to the run API
- **When** a technician opens it at 390x844
- **Then** the sign-in screen renders, body text is at least 16 px, the primary button is at least 48x48, and a text banner "Test target, not for field use" is visible

### MOB-01-AC3: No unexpected network hosts (negative)

- **Given** the app is started with the network off, then on with the API base set
- **When** all outgoing requests are recorded
- **Then** the only host contacted is the configured API base; with the network off the shell still renders and shows the text "Offline"

## Out of scope here

Screens beyond sign-in and a placeholder my day (later entries). Store submission (Deferred).

## Test notes

mobile unit: Jest config, version-pin check script. e2e: Playwright phone viewport on the web export (MR8-25).

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Rule (Scott, Gate 4): Resolved only when every AC is proven live or end to end through the real screens (Jest only where a browser cannot reach); device checks owed, not faked. Status stays **Open**.
- Proven: AC1 PROVEN-JEST (process AC - `npm test` inside /mobile green, 126 suites / 764 passed + 8 skipped, dev_scratch/w5cdev/jest_full.log; exact versions in mobile/package.json).
- NOT-PROVEN AC2: no live spec asserts the "Test target, not for field use" banner, 16 px body text or the 48x48 primary button (every live spec renders sign-in, none checks these); my-day.spec.ts has no run log.
- NOT-PROVEN AC3: ports.spec.ts (only-host check) has no kept run log (K8-87 cites it, no log); no live spec asserts the "Offline" text with the network off.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Jest: dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped).

- MOB-01-AC1: `npm test` inside /mobile only green - dev_scratch/k8127/jest_full.log (156 suites, 846 passed + 8 skipped); every dependency in mobile/package.json is exact (no ^ or ~, checked on disk 2026-11-14); /mobile has its own package.json and lock file - **verified (test deliverable)**.
- MOB-01-AC2: w6e1-shell.spec.ts "E1-01 MOB-01-AC2: sign-in at 390x844 - banner, body text >= 16 px, primary button >= 48x48" passed [70/96] - **verified live**.
- MOB-01-AC3: w6e1-shell.spec.ts "E1-02 MOB-01-AC3: only the API base is contacted; offline the shell renders and says \"Offline\"" passed [71/96] - **verified live**.
