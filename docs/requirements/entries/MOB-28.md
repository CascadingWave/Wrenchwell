---
id: MOB-28
title: "App version compatibility: update-required gate that never discards queued records"
module: "Mobile and offline (MOB)"
priority: Must
phase: run8
slice: "WS-F"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 58 (MOB-28); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-28 (Module E). 1a: API versioned (PLT-29, REUSE)."
decisions: ["Addendum D19", "Addendum G12", "R8-09"]
owner-overlap: "MR8-16 (sync engine pauses), MOB-07 (state blocked_version), PLT-36 (rules change log)"
screens: ["scr-mob-update-required"]
components: ["mobile.app_version.* rules", "VersionGate middleware", "GET /mobile/version-policy"]
---

# MOB-28 - App version compatibility: update-required gate that never discards queued records

## Requirement

Full source text (MOB-28, cmms-business-requirements-E-mobile-and-offline.md line 58): "App version compatibility: the server tells an out-of-date app to update before sync; old queued records are never discarded. **1a:** the API is versioned (PLT-29) and the web app is always the current version"

NET-NEW (grounding section 4: nearest is `GET /api/v1/about` and the X-Api-Version header). Policy is rule data `mobile.app_version.min_<platform>` and `.recommended_<platform>` through the existing rules engine (versioned, different approver, effective-dated, audited). A gate on authenticated `/mobile/*` routes returns 426 `urn:wrenchwell:problem:app_update_required` BEFORE processing when `X-App-Version` is below the minimum; a missing or unparseable version on a mobile route counts as below (fail closed). `GET /mobile/version-policy?platform=&version=` answers ok, update_recommended or update_required pre-auth, status only, rate limited. The app then pauses sync, keeps every queued op (`blocked_version`), stays usable offline and shows "Update required to send your entries". Ruling R8-09: the first release sets minimum equal to the release build; the minimum is only raised by a deliberate, separately approved rule change.

Screens: scr-mob-update-required. Round R1, workstream F.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: an old app must still let her record work; only sending waits.
- Priya Nair [SME]: the pre-auth answer reveals status only, no policy numbers or server version.

## Acceptance

### MOB-28-AC1: Out-of-date app gets 426 before processing

- **Given** minimum for ios is 1.2.0 and the app sends X-App-Version 1.1.9
- **When** it POSTs a time entry
- **Then** the answer is 426 with the app_update_required problem, no record is created and no audit write other than the refusal is made

### MOB-28-AC2: Queue survives (never discarded)

- **Given** 12 queued ops on a 1.1.9 app
- **When** the 426 is received
- **Then** all 12 stay queued in state blocked_version, entry screens still work offline, the banner text is shown, and after updating to 1.2.0 the 12 replay and apply exactly once

### MOB-28-AC3: Pre-auth status only

- **Given** an anonymous caller
- **When** GET /mobile/version-policy?platform=ios&version=1.1.9
- **Then** the answer is {status: update_required} with no minimum number, no server version and no tenant data; more than 60 calls per minute per address are rate limited

### MOB-28-AC4: Rule change needs a different approver (negative)

- **Given** a draft change of the minimum by Administrator A
- **When** Administrator A tries to approve it
- **Then** it is refused; a second Administrator approves, and the change is effective-dated and audited

## Out of scope here

Store-side forced updates. Sync engine internals (MR8-16).

## Test notes

integration: gate order, missing header. unit (mobile): blocked_version handling. api: rate limit.
