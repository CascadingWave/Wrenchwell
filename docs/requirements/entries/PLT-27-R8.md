---
id: PLT-27-R8
title: "Push channel on the notification service: provider interface, fake provider, dispatch job, quiet hours (migration M203)"
module: "Platform (PLT) - notifications"
priority: Must
phase: run8
slice: "WS-F"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-H-platform.md line 66 (PLT-27); Addendum G6, 5.7, S13, D16, D17, D18, D41; grounding section 4 (outbox, delivery log, CHECK in four places); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "PLT-27 (closed for in-app and email). This entry adds push. The earlier entry is not edited."
decisions: ["Addendum D16", "Addendum D17", "Addendum D18", "R8-45"]
owner-overlap: "WOM-33-R8, MR8-20 (registrations and settings), MOB-14, PLT-04"
screens: []
components: ["M203_PushChannel.sql (CHECK widening)", "IPushProvider", "FakePushProvider", "PushDispatchJob", "payload builder"]
---

# PLT-27-R8 - Push channel on the notification service: provider interface, fake provider, dispatch job, quiet hours (migration M203)

## Requirement

Full source text (PLT-27, cmms-business-requirements-H-platform.md line 66): "Notification service: in-app, email and push; English templates; user preferences and quiet hours (emergencies override); escalation rules; delivery log. **Push is 1b** (accepted by the Orchestrator 2026-10-31, PD6), under the model in MOB-29; in 1a an emergency assignment goes by in-app and email with escalation, and the limits of that are stated to the licensee"

REUSE the notification pipeline (`app.notification`, `outbox_message`, `delivery_log_entry`, `notification_preference` with quiet hours, types flagged `emergency`). NET-NEW: migration M203 widens the FOUR channel CHECKs in the M007 tables to include `push` (drop and add, additive); `IPushProvider { SendAsync(PushMessage) -> Accepted | InvalidToken | RetryLater | Rejected }` in Notifications.Contracts with an in-process `FakePushProvider` that records messages for tests; live providers (Expo relay, FCM/APNs, CascadingWave relay) are a documented design and a DISABLED SEAM: NO HttpClient is added and the no-egress structural tests stand (Run 6 webhook precedent). `PushDispatchJob` claims outbox rows per row, marks `sending` with a lease before the provider call, records the outcome, and never resends an `Accepted`; the job evaluates the recipient's access explicitly (a deactivated user gets no push). Payload (D17): generic line "You have a new notification", the opaque notification id and a type code; the licensee may add the work order NUMBER only; never description, asset, site, person, customer or safety text. Quiet hours reuse the preference: only `emergency` types override; others are deferred (delivery log `deferred`) and sent when quiet hours end; in-app delivery is always immediate. Ruling R8-45: the app icon badge count is off by default. RS: push payloads and egress.

Screens: none (server or process work). Round R4, workstream F.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: generic payload, relay credential stays with the licensee.
- Walter Fontaine [SME]: safety and emergency override quiet hours.
- Rosalie Thibodeaux [SME]: assignment and emergency matter; quiet hours respected.

## Acceptance

### PLT-27-R8-AC1: Channel widened without harm

- **Given** existing rows with channel in_app and email
- **When** M203 is applied
- **Then** they are unchanged, `push` is accepted in all four CHECKs, and any other value is refused

### PLT-27-R8-AC2: Payload minimisation (negative)

- **Given** an assignment notification for work order WO-2026-001482 "Boiler 3 gas leak" at Plant 4
- **When** the push message is built in default mode
- **Then** its keys are exactly text, notificationId and type; no description, asset, site, person or customer appears; with the licensee allowing the number it adds WO-2026-001482 only

### PLT-27-R8-AC3: Quiet hours and emergency

- **Given** quiet hours 22:00 to 06:00, a normal assignment at 23:10 and an emergency at 23:12
- **When** both are dispatched
- **Then** the assignment is deferred (delivery log deferred) and sent at 06:00, the emergency is sent at once, and the in-app notice for both is immediate

### PLT-27-R8-AC4: Lease and no double send

- **Given** a provider call that returned Accepted and a worker restart before the outcome write
- **When** the job runs again
- **Then** the row is not re-sent, because it was marked sending with a lease and an Accepted outcome is never resent

### PLT-27-R8-AC5: No egress (negative)

- **Given** the structural no-egress tests
- **When** they run with the push code added
- **Then** they pass: no HttpClient or outbound call exists in the push path

## Out of scope here

Live provider delivery (MR8-32 Deferred).

## Test notes

integration: job, quiet hours, lease. structural: no-egress. isolation: MR8-23.

## Resolution (Run 8 R4, 2026-11-12)

- **Built:** M203 push channel (five channel CHECKs), IPushProvider + FakePushProvider only, PushDispatchJob with claim-send-record (an Accepted push is never re-sent; an interrupted send goes dead with the admin alert), quiet hours with emergency override, sandbox suppression.
- **Evidence:** Commits f681729 (R4a server), 1ebb633 (R4a review fix, verify_f681729.md) and the R4 close commit that carries this block (R4b screens).
- **Amended or owed by ruling:** AC3 amended by K8-45: push defers in quiet hours as built; the 1a in-app deferral is unchanged pending Owner's ruling (the Addendum's 'in-app immediate' sentence contradicts shipped 1a). Real provider delivery is a licensee configuration of a disabled seam (no egress by design).
- **Disposition:** Resolved - built red-first and verified by the automated suites (backend integration against the real API, web vitest, mobile Jest/RNTL); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright desktop/phone runs are owed.
