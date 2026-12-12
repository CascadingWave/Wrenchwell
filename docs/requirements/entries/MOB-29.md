---
id: MOB-29
title: "Push and reachability model: licensee-registered default, hosted exception, how phones reach the server"
module: "Mobile and offline (MOB) - distribution model"
priority: Must
phase: run8
slice: "WS-F"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 59 (MOB-29); Addendum 5.7, 5.8; Business_Requirements DE8c, PD18, PLT-04, PLT-19; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-29 (Module E). Design and install-note text; no live delivery."
decisions: ["Addendum D16", "Addendum D24", "Addendum D41", "R8-49"]
owner-overlap: "MR8-20, PLT-19-R8, MOB-27, PLT-07 (security pack)"
screens: []
components: ["docs/install/mobile-reachability.md", "security pack exception text", "app.config API base check"]
---

# MOB-29 - Push and reachability model: licensee-registered default, hosted exception, how phones reach the server

## Requirement

Full source text (MOB-29, cmms-business-requirements-E-mobile-and-offline.md line 59): "**Push and reachability model (new):** before 1b design, decision **DE8c** is made between (a) a **licensee-registered app**, in which the licensee holds the store developer account and the push relay credential, and (b) a **documented PLT-04 exception**, in which a CascadingWave-held relay credential is used for push and the exception is listed in the security pack (PLT-07). The row also states **how field phones on cellular reach an installed server** (for example the licensee publishes an HTTPS endpoint or provides a VPN) and how that interacts with the IP allow-list (PLT-19). Push payloads carry no work order detail beyond what the licensee allows. Working default: (a), push is 1b (accepted by the Orchestrator 2026-10-31, PR03)"

REUSE: PLT-04 installed-mode rule (no call to CascadingWave or an unconfigured third party). NET-NEW documents and one check. Default model (DE8c a): the licensee registers the app, holds the store accounts and the push relay credential; nothing calls CascadingWave in installed mode. Opt-in exception (DE8c b): customers on CascadingWave hosting may use a CascadingWave-published app with a CascadingWave-held relay, recorded as a documented exception acknowledged by an Administrator and listed in the security pack. The install note states that phones on cellular reach the installed server through the licensee's HTTPS endpoint (default) or a VPN, and how this interacts with the IP allow-list (PLT-19: per group). Payloads carry no work order detail beyond what the licensee allows (D17). Ruling R8-49: release builds refuse an API base that is not https (localhost allowed only in development builds).

Screens: none (server or process work). Round R4, workstream F.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: the push key never leaves the licensee; the exception is visible and signed off.
- Terrence Boudreaux [SME]: the drivers' phones are on cellular, so the endpoint must be reachable.

## Acceptance

### MOB-29-AC1: Install note complete

- **Given** docs/install/mobile-reachability.md
- **When** it is reviewed
- **Then** it states the default model, the hosted exception, the HTTPS or VPN path for cellular, the allow-list interaction and the payload rule, each in plain words

### MOB-29-AC2: HTTPS only in release (negative)

- **Given** a release build configured with http://10.0.0.5:5420
- **When** the app starts
- **Then** it refuses with "This build needs an https server address" and sends nothing

### MOB-29-AC3: Exception recorded

- **Given** a hosted customer choosing the CascadingWave-held relay
- **When** the Administrator saves the settings
- **Then** the acknowledgement is stored with who and when and the security pack lists the exception

## Out of scope here

Store submission and live relay (Deferred).

## Test notes

doc check, unit (mobile): base URL rule, integration: acknowledgement stored (MR8-20).

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** docs/install/mobile-reachability.md (default model, hosted exception, HTTPS/VPN on cellular, allow-list interaction, payload rule); the release https rule checked at app start with the AC2 wording; the hosted exception's acknowledgement stored with who/when and listed in the security pack (docs/security/egress.md, Run 8 section).
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.
