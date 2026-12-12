---
id: MOB-27
title: "Distribution: EAS build profiles and the documented iOS cloud build path (PARTIAL by ruling)"
module: "Mobile and offline (MOB) - distribution"
priority: Must
phase: run8
slice: "WS-F"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 57 (MOB-27); Addendum 5.8, D24, DE7, DE8a, DE8b; Business_Requirements MOB-27; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-27 (Module E). Built: configuration and documentation. NOT done: store submission and a live iOS build (MR8-31 Deferred)."
decisions: ["Addendum D24", "R8-55"]
owner-overlap: "MOB-29, MR8-31 (deferred), MOB-01"
screens: []
components: ["mobile/eas.json", "mobile/app.config.ts", "docs/install/mobile-build.md"]
---

# MOB-27 - Distribution: EAS build profiles and the documented iOS cloud build path (PARTIAL by ruling)

## Requirement

Full source text (MOB-27, cmms-business-requirements-E-mobile-and-offline.md line 57): "**Distribution:** the app reaches phones through the Apple and Google stores or the customer's device management. An Apple Developer subscription exists (P9); who owns it and who publishes the app is open (DE8)"

NET-NEW configuration and docs. `eas.json` profiles `development`, `preview` (internal distribution) and `production`; `app.config.ts` reads the API base and app identifiers from build-time config; documented iOS cloud path (`eas build --platform ios`, the Apple Developer subscription exists per DE8a, the seller identity DE8b is decided before FIRST SUBMISSION, not now); Android through EAS cloud or a Gradle build on a machine with the SDK. The owed manual device checks are listed (install and sign-in on a real iPhone and Android, biometric unlock, background sync after OS kill, push receipt with a real licensee relay, QR scan of printed labels, glove use, photo capture, cellular reach through the licensee endpoint, an airplane-mode day). Ruling R8-55: the repository default bundle id is `com.wrenchwell.technician.dev`; the production identifier is licensee configuration.

Screens: none (server or process work). Round R5, workstream F.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: nothing is submitted and no account credential is stored in the repository.

## Acceptance

### MOB-27-AC1: Profiles present

- **Given** eas.json
- **When** it is read
- **Then** it has development, preview and production profiles and no credential, token or account id value

### MOB-27-AC2: Doc complete

- **Given** docs/install/mobile-build.md
- **When** it is reviewed
- **Then** it gives the iOS cloud steps, the Android steps, the DE8b note, the build-time config keys and the list of owed manual device checks

### MOB-27-AC3: No submission (negative)

- **Given** the repository scripts
- **When** they are searched
- **Then** no script or config submits to a store or calls an Apple or Google account

## Out of scope here

Submission, signing credentials, universal links.

## Test notes

doc check; unit: config parsing.

## Resolution (Run 8 R5, 2026-11-13)

- **Built:** `mobile/eas.json` with the `development` (internal, debug), `preview` (internal, release) and `production` (store, release) profiles and no `submit` section; `mobile/app.json` carries the R8-55 default identifier `com.wrenchwell.technician.dev` (iOS `bundleIdentifier`, Android `package`); `docs/install/mobile-build.md` (linked from `docs/install/README.md`).
- **Evidence:** AC1 - `mobile/eas.json` read: three profiles, no credential, token, account id, project id or Apple/Google key. AC2 - `docs/install/mobile-build.md` sections 4 (iOS cloud), 5 (Android: EAS cloud or Gradle), 6 (DE8b), 2 (build-time keys `EXPO_PUBLIC_API_BASE`, `EXPO_PUBLIC_APP_VERSION`, `EXPO_PUBLIC_APP_BUILD`, identifiers, version) and 7 (13 owed device checks). AC3 - search of `mobile/eas.json`, `mobile/package.json`, `mobile/scripts`, `scripts/` and `e2e-mobile/` for `eas submit`, a `submit` profile, App Store Connect, altool, fastlane and the Play publisher API: no match.
- **Amended or owed by ruling:** No `app.config.ts` was written: the API base is already read at build time from `EXPO_PUBLIC_API_BASE` by `mobile/src/auth/session.ts` (the functional spec's "or equivalent"), and the production identifier is changed in `app.json` on the build machine (licensee configuration, R8-55/DE8c). The "unit: config parsing" test in the test notes is not authored (owed to QA). A real cloud build and store submission are not done (D24, R8-62, MR8-31 Deferred).
- **Disposition:** Resolved - configuration and documentation verified against disk; NOT yet live-verified: no EAS build has been run (needs the builder's Expo and Apple accounts).
