---
id: WRQ-08
title: "Requester sees status and is notified of changes"
module: "Requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 34; Run 3 Architecture Addendum D4, D13"
parent: "WRQ-08 (Module A). Channels per WOM-33 (email and in-app 1a, push 1b, no SMS D8). Depends on WRQ-06, WRQ-13, WOM-04, WRQ-02."
decisions: ["D4", "D13", "D8", "R-1", "R-8"]
owner-overlap: "WRQ-08 owns the requester view, the status mapping and the request notices; WOM-33 owns the notification plumbing"
screens: ["scr-wrq-public-status", "scr-wrq-detail"]
components: []
---

# WRQ-08 - Requester sees status and is notified of changes

## Requirement

Full source row text (Module A line 34): "The requester can see request status and is notified when it changes (received, approved, declined with reason, in progress, completed)."

Screens: scr-wrq-public-status (anonymous, reference code plus emailed token) and scr-wrq-detail (requester view for a signed-in requester). Permission area: `requests` (a Requester sees only own requests); the public page has no permission and is rate-limited.

REUSE: `INotifier.NotifyAsync` with `DedupeKey` (Notifications.Contracts/NotificationContracts.cs), notification types seeded in system-seed.json, templates `app.notification_template`, per-user preferences and quiet hours, the in-app bell (shell/bell-panel.ts) [V grounding A section 7]. NET-NEW: request notification types and templates, the status mapping table, the public status route (`.Public()` with its own rate-limit policy), the emailed status token.

Decision (RS: disclosure, tenant isolation): lookup needs the reference code AND the emailed token; an unknown, wrong-organization or not-yours code returns one generic "we could not find that" answer, rate limited with a delay (R-1, D4). Transport (Requests spec 7.6): the emailed deep link is `/r/status?c=<code>#t=<token>`; the token travels in the URL fragment so it is never sent in a referer or logged by a proxy, and the page posts it.
Decision: the requester-facing labels are a fixed list: Received, Under review, More information needed, Approved, Declined (with the reason as the planner typed it), In progress, Completed. Mapping from the linked work order: Approved, Planned, Scheduled show as Approved; In progress; Completed and Closed show as Completed; Cancelled shows as "Closed without work".
Decision: each change notifies once (dedupe key per request and status); a burst to an anonymous submitter collapses into one digest instead of being dropped; internal comments never appear in a notice (R-8).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: silence is what makes people submit the same request three times; the first "received" notice goes out at once and the status page says that someone is looking, without naming the person [V grounding B2].
- Priya Nair [SME]: notices to an anonymous submitter are rate-limited (WRQ-02), so changes collapse into a digest; the page never names planners, technicians, priority or the work order number [V].
- Walter Fontaine [SME]: the decline text shown to the requester is exactly what the planner entered; nothing is rewritten [INF].
- Push is 1b: the release notes disclose that requesters get email and in-app only [V Addendum D13].

## Acceptance

### WRQ-08-AC1: Status change notifies once

- **Given** a request moving from Submitted to Approved
- **When** the planner approves it
- **Then** the requester receives an email (and an in-app notice if signed in) naming the new status and the reference code, exactly one per change, even if the call is retried

### WRQ-08-AC2: Decline reason is shown, internal text is not

- **Given** a declined request with an internal comment on it
- **When** the requester opens the status page or reads the notice
- **Then** the reason text appears as entered, and the internal comment is absent from the page and from every API response

### WRQ-08-AC3: Lookup without the token (negative)

- **Given** a valid reference code, a made-up code, and a code of another organization
- **When** each is looked up without the emailed token, and with a valid token for a different request
- **Then** every attempt answers the same generic message, nothing identifies which case it was, and repeated attempts hit the rate limit with Retry-After

### WRQ-08-AC4: Work order progress maps to request status

- **Given** an approved request whose work order moves to In progress, Completed, then Closed
- **When** each change happens
- **Then** the requester sees In progress, then Completed (one notice for Completed, none extra for Closed), and the audit trail records `requests.request.status_notified`

### WRQ-08-AC5: Phone and slow link

- **Given** a requester on a phone at 320 px on a slow link who opens the emailed status link in the mail app browser
- **When** the page loads
- **Then** it renders without sign-in, cookies or local storage, shows the status and visible comments, and shows a plain retry message if the fetch fails

## Out of scope here

Push (1b). SMS (D8). Requester replies as a free thread (JD1: replies go through the request). Asset or work order numbers on the public page.

## Test notes

backend: status mapping table, dedupe key, digest collapse. api: generic answer on bad code or token, rate limit. e2e (@phone): status page at 320 px.
