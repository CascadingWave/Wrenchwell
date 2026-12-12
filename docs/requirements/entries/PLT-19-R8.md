---
id: PLT-19-R8
title: "Session and IP allow-list interplay for field phones; shared-device idle values"
module: "Platform (PLT) - mobile touch"
priority: Should
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-H-platform.md line 48 (PLT-19); Business_Requirements PLT-19, MOB-29; grounding section 3 (session rules, badge.idle_minutes 5, signature.shared_idle_minutes 10); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "PLT-19 (closed for 1a). Only the mobile-related parts are in Run 8."
decisions: ["Addendum D2", "Addendum D4", "R8-44"]
owner-overlap: "MOB-29, MOB-22, MOB-21, MR8-21 (settings screen)"
screens: ["scr-dev-settings"]
components: ["mobile.* rules bounds", "allow-list warning text", "shared idle rule"]
---

# PLT-19-R8 - Session and IP allow-list interplay for field phones; shared-device idle values

## Requirement

Full source text (PLT-19, cmms-business-requirements-H-platform.md line 48): "Session timeout configurable; optional **IP allow-list** by user or group. **Note for phones:** an allow-list breaks sign-in for field phones on cellular, so the screen warns of this and the list can be applied per group (for example office roles only); how field phones reach an installed server is MOB-29. **On shared devices** (PLT-53 stations, workstation mode MOB-22) a shorter admin-set idle timeout applies, switching user needs the next user to authenticate, and every signature re-authenticates (MOB-18)"

REUSE: session timeout rules, optional IP allow-list by user or group, shared-device idle rule. NET-NEW for mobile: rule bounds for `mobile.session.*` (access 15 minutes fixed, refresh idle 14 days admin 1 to 30, absolute 30 days admin up to 60); the devices settings screen warns "An IP allow-list blocks field phones on cellular. Apply it per group"; the shared device idle timeout is the shorter admin-set value (default 5 minutes). Sign-in from a blocked address answers the same generic refusal as the web. Ruling R8-44: no session lifetime has a regulatory number in code; all are rule data.

Screens: scr-dev-settings. Round R4, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a global allow-list would lock every phone out the day it is turned on; the warning is required.

## Acceptance

### PLT-19-R8-AC1: Warning shown

- **Given** an Administrator enabling an allow-list for a group that includes technicians
- **When** the setting is saved
- **Then** the screen first shows the cellular warning and requires a confirmation

### PLT-19-R8-AC2: Blocked address (negative)

- **Given** a mobile sign-in from an address outside the group allow-list
- **When** it is tried
- **Then** the generic refusal is returned, no tokens issue, and the attempt is audited

### PLT-19-R8-AC3: Bounds

- **Given** an admin sets refresh idle to 90 days
- **When** it is saved
- **Then** it is refused as above the 30 day bound

## Out of scope here

Network design (MOB-29).

## Test notes

integration: rule bounds, allow-list on mobile route. e2e: warning.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** Mobile session values from rule data (access 15 min, refresh idle/absolute with save-time bounds), the IP allow-list on mobile sign-in, refresh and badge, the phone warning on the teams/users address-range screens (K8-52).
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** AC1's 'confirmation' is the K8-52 warning + link.
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.
