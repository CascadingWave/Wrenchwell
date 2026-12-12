---
id: WOM-33-R8
title: "Push for assignment, status change, approval needed, overdue and emergency (push part of WOM-33)"
module: "Work orders (WOM) - notifications"
priority: Must
phase: run8
slice: "WS-F"
status: Resolved
source: "Business_Requirements/cmms-business-requirements.md line 101 (WOM-33); Addendum 5.7; grounding section 4 (seeded notification types with channels and emergency flag); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "WOM-33 (closed for email and in-app). Push is the 1b part (PD6). No SMS in Phase 1."
decisions: ["Addendum D16", "Addendum D18", "R8-46"]
owner-overlap: "PLT-27-R8, MOB-14, MR8-20"
screens: ["scr-mob-settings", "scr-mob-notifications", "scr-mob-push-prefs"]
components: ["seed notification types channels += push", "preferences"]
---

# WOM-33-R8 - Push for assignment, status change, approval needed, overdue and emergency (push part of WOM-33)

## Requirement

Full source text (WOM-33, cmms-business-requirements.md line 101): "Push, email and in-app notifications for assignment, status change, approval needed, overdue and emergency. Users set preferences and quiet hours; emergencies override quiet hours. **No SMS in Phase 1 unless the Orchestrator decides otherwise** (consent rules). **Phase:** email and in-app are 1a; push is 1b, together with the push and reachability model (PR03 1.3). Until push ships, emergency assignment in 1a uses email and in-app, so sites should not rely on a phone being checked."

REUSE the seeded notification types and per-person preferences stored on the server (UI Standard 9.12). NET-NEW: add `push` to the channels of the types for assignment, status change, approval needed, overdue and emergency; a person may turn push off per type and keeps the in-app notice; no SMS. Ruling R8-46: push is OFF until the organization enables push settings (MR8-20) and the person registers a device; the defaults for a new person are push on for assignment and emergency, off for status change and overdue.

Screens: scr-mob-settings, scr-mob-notifications, scr-mob-push-prefs. Round R4, workstream F.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: tell me when I get a job or there is an emergency; do not buzz me for every status change.

## Acceptance

### WOM-33-R8-AC1: Assignment push

- **Given** push enabled for the organization, a registered device, and a work order assigned to the technician at 10:00
- **When** the notification is created
- **Then** a push outbox row exists in addition to the in-app notice and the delivery log records the outcome

### WOM-33-R8-AC2: Opt-out keeps in-app

- **Given** the person turned push off for assignment
- **When** another assignment arrives
- **Then** only the in-app notice is created

### WOM-33-R8-AC3: No SMS (negative)

- **Given** any type
- **When** channels are listed
- **Then** sms is not a channel anywhere

### WOM-33-R8-AC4: Disabled organization

- **Given** push not enabled in MR8-20 settings
- **When** an emergency is raised
- **Then** the in-app and email paths work and no push row is created

## Out of scope here

Provider delivery (Deferred).

## Test notes

integration: channel selection per type. unit: defaults.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** Push in preferences for the five WOM-33-R8 types (R8-46 defaults for new people), emergency not switchable off, push refused while the organization has push off, pushEnabled on the preferences view; web and mobile preference screens.
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** Existing people's saved preferences are not overwritten by the new defaults (K8-61 #2, a ruling).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.
