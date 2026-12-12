---
id: PLT-27
title: "Notification service (in-app and email; push deferred)"
module: PLT
priority: Must
phase: 1a
slice: S1
status: Closed
closed: "2026-10-31, merged in 92a428e (Run 1, PR 1)"
source: "Business_Requirements/cmms-business-requirements-H-platform.md"
decisions: ["DH7", "A14"]
owner-overlap: "Owner. WOM-33, PLN-10, WRQ-08 define events only [V cmms-panel-review-01 s3]."
screens: ["scr-ntf-inbox-list", "scr-ntf-preferences", "scr-ntf-delivery-list", "ref-ntf-templates", "ref-ntf-escalation-rules"]
components: []
---

# PLT-27 - Notification service (in-app and email; push deferred)

## Requirement

Verbatim from the Module H table (priority column: Must (1a email and in-app; 1b push); source: CMP 2/4 push; SME:PN, RT; WOM-33; open question: DH7):

> Notification service: in-app, email and push; English templates; user preferences and quiet hours (emergencies override); escalation rules; delivery log

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair: outbox plus worker, retry with backoff, dead-letter alert, per-tenant SMTP with test-send, no remote images, emergency overrides quiet hours [V Consult_Priya_Nair s5].
- Rosalie Thibodeaux: emergency notifications are pinned and not hideable by quiet hours; acknowledgement stops escalation [V spec scr-ntf-inbox-list; SME].
- Deferral: push is 1b (provider chosen later); the preferences screen states push is not available instead of showing a dead control [V TraceabilityMatrix PLT-27; spec scr-ntf-preferences].

## Acceptance

### PLT-27-AC1: In-app inbox is recipient-scoped

- **Given** notifications addressed to users A1 and A2
- **When** A1 opens the inbox
- **Then** only A1's notifications appear, and opening the subject record applies A1's normal permissions

### PLT-27-AC2: Quiet hours and emergency override

- **Given** a user with quiet hours set, then a normal and an emergency notification during them
- **When** both are dispatched
- **Then** the normal one is deferred, the emergency one is delivered and pinned and cannot be switched off

### PLT-27-AC3: Escalation

- **Given** an escalation rule with a wait and a repeat limit
- **When** the notification is not acknowledged in time
- **Then** it escalates to the named role, team or user up to the limit, each escalation is logged, and it never reveals the subject record to someone who lacks permission; Acknowledge stops it

### PLT-27-AC4: Delivery log and dead letter

- **Given** email delivery that fails repeatedly
- **When** the retry limit is reached
- **Then** the message is shown as dead with last error, an administrator alert is raised, and Retry dead message re-queues it

### PLT-27-AC5: Mail not configured

- **Given** no mail server configured
- **When** a notification with email channel is sent
- **Then** in-app still works and the delivery screen says mail is not configured

### PLT-27-AC6: Push is not offered

- **Given** the preferences screen
- **When** it is inspected
- **Then** it states push is not available in this version; no push channel can be selected

### PLT-27-AC7: Template safety (edge)

- **Given** an admin edits a template to include a secret or a remote image
- **When** it is saved
- **Then** the secret is refused and remote images or outside links are refused; a preview shows a sample

### PLT-27-AC8: Isolation (negative)

- **Given** the delivery log of B
- **When** A's admin opens it by id
- **Then** 404

## Out of scope here

Push (1b); SMS (none in version one); bounce handling beyond manual in 1a.

## Open questions

- Default quiet-hours behaviour for roles on call.

## Test notes

backend: outbox, retry, quiet-hour, escalation unit tests. api: inbox/delivery endpoints. e2e: preferences and inbox. ops-script: SMTP stub in-process.

## Closure (Run 1)

Closed by the Developer at Run 1 close-out under the Orchestrator's closure rule (D77). One line per acceptance scenario: named test evidence, walk-record evidence (docs/runbooks/walk-records.md E1-E4), or a recorded deviation.

- AC1: evidence NotificationServiceTests.PLT27_AC1_GivenNotificationsForTwoUsers_WhenEachOpensInbox_ThenOnlyOwnAppear; notifications-r3.spec.ts: 'PLT-27 AC1: the bell opens the inbox of the signed-in user; states are named, never a blank list'; notifications.spec.ts: 'scr-ntf-inbox-list (PLT-27 AC1-AC3) (describe block)'
- AC2: evidence NotificationPolicyTests.PLT27_AC2_GivenOvernightWindowEveryDay_WhenChecked_ThenQuietUntilEnd; NotificationPolicyTests.PLT27_AC2_GivenWeekdayWindow_WhenWeekend_ThenOnlyFridayNightCounts; NotificationServiceTests.PLT27_AC2_GivenQuietHours_WhenNormalAndEmergencyDispatched_ThenNormalDeferredEmergencyPinned
- AC3: evidence NotificationServiceTests.PLT27_AC3_GivenEscalationRule_WhenNotAcknowledged_ThenEscalatesUpToLimitAndAcknowledgeStops; notifications.spec.ts: 'scr-ntf-inbox-list (PLT-27 AC1-AC3) (describe block)'
- AC4: evidence MailDeliveryTests.PLT27_AC4_GivenFailingDelivery_WhenRetryLimitReached_ThenDeadAlertedAndRetryRequeues
- AC5: evidence NotificationServiceTests.PLT27_AC5_GivenNoMailServer_WhenEmailNotificationSent_ThenInAppWorksAndLogSaysNotConfigured; notifications-r3.spec.ts: 'PLT-27 AC4/AC5 + PLT-28: the delivery log states mail configuration and lists attempts with outcomes'
- AC6: evidence NotificationServiceTests.PLT27_AC6_PLT28_AC6_GivenChannelOptions_WhenInspected_ThenNoPushNoSms; notifications-r3.spec.ts: 'PLT-27 AC2/AC6: preferences save through the form and persist; emergency types are always on; push is not offered'; notifications.spec.ts: 'scr-ntf-preferences (PLT-27 AC2, AC6; PLT-28 AC6) (describe block)'
- AC7: evidence NotificationPolicyTests.PLT27_AC7_GivenLengthBoundaries_WhenChecked_ThenMaxPlusOneRefused; NotificationServiceTests.PLT27_AC7_GivenTemplateOverride_WhenSaved_ThenSecretsAndRemoteContentRefusedAndPreviewShown
- AC8: evidence NotificationServiceTests.PLT27_AC8_GivenOrgBDeliveryLog_WhenOrgAAdminOpensById_Then404
- Review fix round 2 (D90, C2): escalated copies never carry a protected body or a single-use link; secret-carrying types cannot get escalation rules; the link placeholder is refused in subject overrides - R6j_C2_* (6 tests)
