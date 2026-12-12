---
id: WRQ-09
title: "Safety-concern requests: bypass hold, second reviewer, fallback, escalation"
module: "Requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 35; PR03 3.3; Run 3 Architecture Addendum D2, D3, D12"
parent: "WRQ-09 (Module A). Depends on WRQ-12 (hold), WRQ-06 (decline), WOM-08, notifications with escalation."
decisions: ["D2", "D3", "D12", "R-3", "R-13", "R-17"]
owner-overlap: "WRQ-09 owns the safety path and escalation; WRQ-12 owns the hold and rate limits; WRQ-06 owns decline; WOM-08 owns the work order safety flag"
screens: ["scr-wrq-intake-admin", "scr-wrq-queue", "scr-wrq-detail"]
components: []
---

# WRQ-09 - Safety-concern requests: bypass hold, second reviewer, fallback, escalation

## Requirement

Full source row text (Module A line 35): "A request marked as a safety concern bypasses the hold for unknown contacts (WRQ-12) and goes immediately to designated reviewers. The bypass is rate-limited per link and per contact (admin-set limits), so it cannot be used to flood reviewers. It cannot be declined without a second reviewer; where no second reviewer is available (small site or one-person shift) a named fallback reviewer (for example the on-call supervisor) is used, so the request never deadlocks. It escalates if no one acknowledges it within an admin-set time."

Screens: scr-wrq-intake-admin (designated reviewers per site, fallback reviewer, acknowledgement window, bypass rate limits), scr-wrq-queue (safety items pinned on top, Needs acknowledgement) and scr-wrq-detail (Acknowledge, Unflag with reason, Request second review). Permission area: `requests` with `requests.triage` and a safety-acknowledge verb [INF]; settings need `requests.administer`.

REUSE: `escalation_rule` (NotificationTypeId, WaitMinutes, TargetKind role/team/user) and the notifier with emergency types that cannot be switched off [V grounding A section 7]; `RequestLimits.cs` limiter for the per-link and per-contact bypass limit [V section 8]. NET-NEW: `safety_escalation` (acknowledged_at, escalated_at, level), the safety flag on `work_request`, the pending-second-review state, the designated and fallback reviewer settings, the safety notification types.

Decision (RS: roles, safety): enabling a public intake link is blocked until designated reviewers and a fallback reviewer are set (R-3).
Decision (RS: roles, safety): a safety-flagged request cannot be Declined by one person; it moves to Pending second review and is declined only when a different reviewer confirms; if the site has no second reviewer the named fallback reviewer confirms; if there is none, the request cannot be declined, stays open and escalates (R-17).
Decision: an unconfirmed contact does not hold a safety-flagged request; it reaches triage at once and is shown as "contact not confirmed" (R-13). Past the bypass limit further safety submissions go to the normal hold and reviewers get one rate-limit digest.
Decision: a reviewer may unflag a request with a reason (audited) but cannot decline alone.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a one-person night shift where the only reviewer is also the repairer needs the fallback reviewer; the system records, it does not claim the hazard is handled [V grounding B2].
- Rosalie Thibodeaux [SME]: an operator who flags every request as safety to jump the queue is handled by unflag-with-reason, not by blocking the flag [V].
- Priya Nair [SME]: the bypass is the only brake against a flood of fake safety reports, so the rate limit must be tested [V].
- Time limits and the fallback rule are to be set with a practitioner [U]; the defaults are admin settings, not claims of adequacy.

## Acceptance

### WRQ-09-AC1: Safety bypass reaches reviewers at once

- **Given** an anonymous submission with the safety concern ticked from an unconfirmed contact, with hold enabled on the link
- **When** it is submitted
- **Then** it skips the hold, the designated reviewers are notified by email and in-app immediately, the row shows Needs acknowledgement, and the audit trail has `requests.request.safety_flagged`

### WRQ-09-AC2: No decline by one reviewer (negative)

- **Given** a safety-flagged request and one reviewer
- **When** the reviewer chooses Decline
- **Then** the request goes to Pending second review and is not Declined; a different reviewer (or the fallback reviewer at a one-person site) confirms and only then it is Declined with `requests.request.decline_confirmed`; with no second or fallback reviewer the decline is refused and the request stays open

### WRQ-09-AC3: Escalation when nobody acknowledges

- **Given** a safety request not acknowledged within the admin-set time
- **When** the time passes
- **Then** an escalation notice goes to the next level, `requests.request.safety_escalated` is audited, and acknowledging stops further escalation with `requests.request.safety_acknowledged`

### WRQ-09-AC4: Bypass rate limit and tenant scope

- **Given** the same contact exceeds the bypass limit, and a reviewer of another site or organization
- **When** more safety submissions arrive and the other reviewer tries to read or act on the request
- **Then** further submissions go to the normal hold with one digest to reviewers, and the other reviewer receives 404 with no hint

### WRQ-09-AC5: Phone case

- **Given** a reviewer on a 320 px phone at night on a slow link
- **When** they open the notification and acknowledge
- **Then** Acknowledge is a single large target at the top of the detail screen, a failed save shows Not saved with Retry (idempotent, one acknowledgement), and the escalation timer is not cancelled by a failed save

## Out of scope here

Workflow rules that could suppress the path (PLT-58, Run 4: rules cannot suppress it). Push notification (1b). Setting the real time limits (practitioner).

## Test notes

backend: state table with Pending second review, escalation job with a fake clock. api: 403/404 cases, rate limit per link and per contact. e2e (@phone): acknowledge. Settings guard: link cannot be enabled without reviewers.
