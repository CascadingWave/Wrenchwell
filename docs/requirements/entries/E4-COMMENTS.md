---
id: E4-COMMENTS
title: "Comments and @mentions on requests and work orders (roadmap E4): request side and notification"
module: "Comments (Module J), Requests (WRQ)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Roadmap E4 (line 62); Runs/Run3 stage3_registry.md extras; Architecture Addendum v1 D11; grounding_B2.md section 4; round R5"
parent: "Roadmap E4: 'Comments and @mentions on requests, work orders and assets (CR-01; WOM-57 to 60, WOM-64) | M | [NEXT] | Should. Competitive gap (MaintainX, Limble). Fits the work orders slice (S2). Requirements in Module J'. Rows WOM-57, 58, 59, 60, 64 carry the work order rules; this entry covers the request side and the notification path."
decisions: ["D11", "D13", "JD1", "R-8", "R-9", "R-11", "R-17", "R-18"]
owner-overlap: "WOM-57..60, 64 own the comment rules; WRQ-06 and WRQ-08 own triage and the requester status; this entry owns how comments attach to a request, the requester reply, and the notices"
screens: ["scr-cmt-thread", "scr-wrq-detail", "scr-wom-detail", "scr-wrq-public-status"]
components: []
---

# E4-COMMENTS - Comments on requests and work orders

## Requirement

Roadmap E4 text: "Comments and @mentions on requests, work orders and assets (CR-01; WOM-57 to 60, WOM-64) | M | [NEXT] | Should. Competitive gap (MaintainX, Limble). Fits the work orders slice (S2). Requirements in Module J". Module J boundary: a comment never replaces a structured field (status, reason for delay, failure code); comment text is untrusted content for AI; no AI thread summaries. Decision JD1 (accepted): external requesters read visible comments only; replies go through the request itself.

This entry fixes what the WOM rows leave open on the request side. The one comment service (WOM-57) serves two subject types in Run 3: request and work_order (asset comments are deferred, ruling R-9). On a request, a staff 'ask for information' (scr-wrq-detail) is a requester-visible comment by definition. The requester answers through the public status page (scr-wrq-public-status): the reply appends a `requester_reply` entry authored by the contact, shown in the thread as a visible comment, rate-limited, with no account and no thread of its own (anonymous requesters cannot post a free comment thread). The WRQ-06 request-reply note is not built (R-18).

Reuse status: NET-NEW comment subject type 'request' on the comment aggregate (WOM-57) and the requester reply path; REUSE the public status lookup of Addendum D4 (reference code plus emailed token), the rate limit policy `public-intake` (`Api/Infrastructure/RequestLimits.cs`, new named policy per D3), `INotifier` (`Notifications.Contracts/NotificationContracts.cs`) for in-app and email, and `IAuditWriter`. On conversion (WRQ-13) comments are carried to the work order with visibility copied and never widened. A comment on a safety-flagged item notifies the designated reviewers.

Permission areas: comments (view, create, edit, administer, moderate) and requests (view at the record's site). Requester role: comments only on own requests, visible-to-requester only. Operator role: own requests only. Auditor: read.

Decision (RS, disclosure and roles): internal is the default everywhere (R-11); requester notices (WRQ-08) are sent only for requester-visible comments; internal comment emails carry a link only (R-8). Decision: no push (1b), disclosed in release notes.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: an internal comment must never reach a requester path or an emailed body; the audit packet includes internal comments with visibility labelled, no stripping [V grounding_B2 section 4].
- Priya Nair [SME]: the mention typeahead returns only viewable users; the rejection message never confirms that someone exists [V grounding_B2 section 4].
- Rosalie Thibodeaux [SME]: a comment with a photo from a phone on a weak link keeps its draft and shows progress and retry (MOB-25) [V grounding_B2 section 4].
- A requester reply flood is a spam vector [INF]; the reply is rate limited per request and per link.
- Decline of a safety request when the only reviewer is the requester or assignee follows R-17 (fallback reviewer; else stays open and escalates) [V grounding_B2 R-17].

## Acceptance

### E4-COMMENTS-AC1: Ask for information and requester reply

- **Given** a request in review on scr-wrq-detail
- **When** staff post 'Ask for information' and the requester answers on scr-wrq-public-status
- **Then** the staff comment is requester-visible and notifies the requester, the reply appends a requester_reply comment authored by the contact, the request returns to the reviewer's queue, and audit events comments.comment.posted are written for both

### E4-COMMENTS-AC2: Internal never reaches the requester (negative)

- **Given** a request with an internal comment and an emailed notice for a visible comment
- **When** the requester opens the status page and reads the email
- **Then** the internal text appears in neither the page, any API response nor the email, and the visible comment email carries only the permitted text

### E4-COMMENTS-AC3: Carried to the work order on conversion

- **Given** a request with two visible comments and one internal comment, converted by a planner
- **When** the work order is opened on scr-wom-detail
- **Then** all three comments are present with their original visibility (none widened), the author and time are kept, and one audit event requests.request.converted references the carried thread

### E4-COMMENTS-AC4: Safety-flagged notification and reply abuse (SME edge)

- **Given** a safety-flagged request, and a requester sending many replies
- **When** a comment is posted on the request and the reply limit is exceeded
- **Then** the designated reviewers are notified in-app and by email, further replies from the link are refused with 429 and a generic message, and the reviewers are not flooded (one digest notice per window)

### E4-COMMENTS-AC5: Tenant isolation and phone use

- **Given** a staff user of organization B and a requester on a 320 px screen with a slow link
- **When** B requests the request thread by id, and the requester sends a reply that fails once
- **Then** B gets 404, the requester's text is kept with Retry and exactly one reply exists afterwards, and no PII from the public form remains on the device after the session

## Out of scope here

Asset comments (R-9), push (1b), WRQ-06 fallback note (R-18), threaded replies, AI summaries, comment export beyond the audit packet.

## Open questions

- Reply rate limit values per request and per link (lean: from configuration, stricter than staff).

## Test notes

backend: request subject type, requester_reply path, visibility copy on conversion. api: server-side filtering, 404 across organizations, 429. isolation: `comment` class covers both subject types. e2e (@phone): status page reply.
