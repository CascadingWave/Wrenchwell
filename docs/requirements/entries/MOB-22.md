---
id: MOB-22
title: "Workstation (shared device) mode: per-user partitions, user switch and idle timeout"
module: "Mobile and offline (MOB) - shared devices"
priority: Should
phase: run8
slice: "WS-E"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 47 (MOB-22); Addendum 5.4, D14; Business_Requirements DE6, PLT-19, PLT-53; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-22 (Module E). First to cut under D43 after voice if time is short."
decisions: ["Addendum D43", "R8-42"]
owner-overlap: "MOB-18, PLT-53-R8, PLT-19-R8, MOB-19"
screens: ["scr-mob-workstation", "scr-mob-unlock"]
components: ["per-user store partitions", "user switch", "POST /mobile/auth/badge"]
---

# MOB-22 - Workstation (shared device) mode: per-user partitions, user switch and idle timeout

## Requirement

Full source text (MOB-22, cmms-business-requirements-E-mobile-and-offline.md line 47): "**Workstation mode:** several users sign in on one shared device, and every action is tied to the signed-in user (re-authentication on a shared device per MOB-18 and PLT-19). **No 1a requirement depends on this row:** the shared-device sign-in used in the first release is specified in PLT-53"

NET-NEW. The mode is chosen at first run by an Administrator-enabled device flag (registry `mode`). Each user has a separate store partition and key (same keystore); switching users requires the next user's own authentication (badge QR plus PIN through `/mobile/auth/badge`, REUSE of `BadgeService` with its generic refusal, or password plus MFA); idle timeout 5 minutes (rule); no user sees another's queue, cache or drafts; every action and signature is tied to the signed-in user (MOB-18). Ruling R8-42: at most 20 user profiles per device; a profile with unsynced entries cannot be removed.

Screens: scr-mob-workstation, scr-mob-unlock. Round R4, workstream E.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: one tablet on the shop wall shared by the crew.
- Priya Nair [SME]: nobody inherits someone else's session.

## Acceptance

### MOB-22-AC1: Partitions

- **Given** users A and B on one device, A has 3 queued entries
- **When** B signs in
- **Then** B sees none of A's entries, and A's 3 stay queued under A's partition

### MOB-22-AC2: Idle switch

- **Given** 5 minutes without input
- **When** the idle timer expires
- **Then** the screen returns to the user picker and the next action requires the next user's authentication

### MOB-22-AC3: Badge refusal (negative)

- **Given** a wrong PIN with a valid badge, and an unknown badge
- **When** each is tried
- **Then** both show the same generic message and follow the existing lockout

### MOB-22-AC4: Profile removal guard

- **Given** a profile with 2 unsynced entries
- **When** an Administrator tries to remove it
- **Then** it is refused with "2 entries are waiting"

## Out of scope here

Registry flag UI (MR8-21).

## Test notes

unit (mobile): partitions. integration: badge route (REUSE). RNTL: user picker.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** Workstation mode set by an administrator (K8-57); per-user LocalStore partitions (own sqlite file and key per user, K8-63), user picker, 20-profile cap, a profile with unsynced entries cannot be removed, idle sign-out from the server's minutes, badge user switch with no fingerprint/face, own PIN per signature; identity fail-closed (K8-65).
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.
