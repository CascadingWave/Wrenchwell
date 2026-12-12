---
id: WRQ-07
title: "Merged and duplicate requests stay linked; merge reversible; spam disposition"
module: "Requests (WRQ)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 33; Run 3 Architecture Addendum D2, D18; ruling R-10"
parent: "WRQ-07 (Module A). Depends on WRQ-06, WRQ-13, the asset history view, the Retention module."
decisions: ["D2", "D10", "D18", "R-10"]
owner-overlap: "WRQ-07 owns merge, un-merge and spam disposition; WRQ-06 owns the triage host; the Retention module owns purge"
screens: ["scr-wrq-detail", "scr-wrq-queue"]
components: []
---

# WRQ-07 - Merged and duplicate requests stay linked; merge reversible; spam disposition

## Requirement

Full source row text (Module A line 33): "Merged and duplicate requests stay linked to the surviving work order and appear in the asset's history. A merge is reversible and logged (who, when, reason); un-merging restores the request to the queue with its own history. A request declined as spam is removed from the queue and kept for a short admin-set retention period, then purged by policy; spam disposition is not a normal decline and does not notify the submitter."

Screens: scr-wrq-detail (merge dialog, Un-merge action, Mark spam) and scr-wrq-queue (Spam tab, admin restore); the existing asset detail history tab gains merged requests. Permission area: `requests` with `requests.triage`; spam disposition needs the named verb `requests.spam` (Requests spec 13) and spam restore needs `requests.administer`.

REUSE: the asset Timeline contract `ITimelineSource` (Assets.Contracts/TimelineContracts.cs:9, example CustodyTimelineSource) to show merged requests on the asset history; the Retention module record-type catalog and policy engine (record type registered per PEN-13); `IAuditWriter` [V grounding A sections 1, 2; grounding B2 0.1]. NET-NEW: `request_duplicate_link` (merge link with reason), the spam disposition status, the timeline source for requests.

Decision (RS: retention, audit): spam requests are purged only by the retention engine after 30 days by default (admin-set); the audit rows of the request and of the purge are kept; an admin may restore until purge (R-10).
Decision (RS: roles): spam disposition is never available on a safety-flagged request and needs its own permission; both attempts are audited.
Decision: merge never deletes; the merged request keeps its own history and attachments, and the surviving work order shows it as a linked item.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: purging spam deletes content, yet an auditor must still see that a purge occurred and under which policy; the audit row stays [V grounding B2].
- Priya Nair [SME]: spam disposition could hide a legitimate safety report; it is permissioned, blocked on safety-flagged requests, and audited [V].
- Anil Raman [SME]: merged requests in the asset history are a signal of repeat reports; they must show the merge reason, user and time [INF].
- Marcus Delacroix [SME]: a merge to the wrong work order must be undone in one step without losing the request's own history [INF].

## Acceptance

### WRQ-07-AC1: Merge links and shows in asset history

- **Given** a request merged into work order W for asset A
- **When** a user with asset history access opens A's history tab
- **Then** the request appears linked to W with the merge reason, user and time, and `requests.request.merged` was written

### WRQ-07-AC2: Un-merge restores the request

- **Given** a merged request
- **When** a planner un-merges it with a reason
- **Then** it returns to the queue as In review keeping its own history, the link to W is closed (not deleted), and `requests.request.unmerged` is written; an un-merge without a reason is refused

### WRQ-07-AC3: Spam disposition (negative and permission)

- **Given** a normal request, a safety-flagged request, and a planner without the spam permission
- **When** each is dispositioned as spam
- **Then** the normal request leaves the queue with no notice to the submitter and `requests.request.spam_marked` is written; the safety-flagged request is refused; the planner without the permission gets 403; a user of organization B gets 404

### WRQ-07-AC4: Spam retention and restore

- **Given** a spam request inside its retention period and one past it
- **When** an admin restores the first and the retention job runs for the second
- **Then** the first returns to the queue (audited); the second is purged by policy only, the audit rows remain, and no user delete action exists for either

### WRQ-07-AC5: Phone view

- **Given** a planner on a 320 px phone
- **When** they merge a request into a work order from the detail screen
- **Then** the merge dialog fits without sideways scroll, search results are tappable, and a failed save shows Retry without losing the reason text

## Out of scope here

Duplicate suggestions at submission (WRQ-15). AI duplicate detection (DI3, later).

## Test notes

backend: merge and un-merge link rows, spam purge by policy only. api: permission matrix, 404 across organizations, safety-flag refusal. e2e: merge and un-merge, asset history. Retention record types registered for request and spam request.
