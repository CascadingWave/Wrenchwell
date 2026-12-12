---
id: WRQ-06
title: "Request triage queue: approve, merge, decline, ask for information"
module: "Requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 32 (amended in Module J line 22); Run 3 Architecture Addendum D2, D11, D12"
parent: "WRQ-06 (Module A). Requirement: 'A triage queue lets a planner approve a request (creating a work order), merge it into an existing work order, decline it with a required reason, or ask the requester for more information.' Depends on WRQ-13, WRQ-07, WRQ-09, WRQ-08, WOM-57/60."
decisions: ["D2", "D11", "D12", "R-13", "R-18"]
owner-overlap: "WRQ-06 owns the triage actions and queue; WRQ-13 owns conversion; WRQ-07 owns merge and spam; WRQ-09 owns the safety path; the comment service owns the thread"
screens: ["scr-wrq-queue", "scr-wrq-detail"]
components: []
---

# WRQ-06 - Request triage queue: approve, merge, decline, ask for information

## Requirement

Full source row text (Module A line 32, as amended by Module J): "A triage queue lets a planner approve a request (creating a work order), merge it into an existing work order, decline it with a required reason, or ask the requester for more information. **Asking for more information uses the WOM-57 comment thread, not a second messaging mechanism (Panel Review 02).** **Fallback (PR03, Module J fold-in):** WOM-57 (the comment service) is Should, so until WOM-57 ships, WRQ-06 uses a simple request-reply note on the request. The request-reply note is replaced by the WOM-57 thread when it ships, and earlier notes are carried over."

Screens: scr-wrq-queue (list: safety pinned first, then oldest first; filters site, category, status, safety, age; tabs Needs triage, Held, Needs information, Spam) and scr-wrq-detail (approve, merge, decline with reason, ask for information, mark spam). Permission area: `requests` with `requests.triage` (view, edit, administer exist as the standard actions); bulk actions are decline, route and mark spam only, never bulk approve.

REUSE: list shell pieces in frontend/src/app/shell/table (sort, filter-chips, saved-filters, status-badge, empty-state), the lifecycle pattern of Modules.Assets/TransferService.cs (status checks plus DB CHECK on `status`), row-version concurrency (412 `ConcurrencyException`), `IAuditWriter`, `INotifier` [V grounding A sections 2, 3, 7, 9]. NET-NEW: the `work_request` aggregate and its state table (D2: New, Awaiting confirmation, In review, Needs information, Approved/Converted, Declined, Duplicate, Spam, Withdrawn), the `requests` permission area (three places plus UpgradeAreas), the queue and detail screens, the decline-reason list (config list kind `reason`, REUSE mechanism, NET-NEW seed).

Decision: the WRQ-06 request-reply note fallback is NOT built; "Ask for more information" posts a requester-visible comment on the WOM-57 thread (R-18, D11). If the comment service slips past its round, the note is built and carried over. Conscious deviation from the fallback text, recorded here for the decision register.
Decision (RS: roles, audit): approve, decline and merge each require `requests.triage` at the request's site; a request outside the user's sites answers 404.
Decision: a Needs-information request never auto-closes; it shows an age flag after an admin-set number of days.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: two planners open the same request, one approves and the other declines; the second action must fail with a clear message (row-version check), never create two work orders [V grounding B2].
- Walter Fontaine [SME]: a safety-flagged request cannot be declined by one person (WRQ-09); the Decline action is replaced by "Request second review" on such rows [V].
- Rosalie Thibodeaux [SME]: the planner asks a question and the requester never answers; the queue shows the age, nothing is closed silently [INF].
- Priya Nair [SME]: the queue must not show requests for sites outside the reviewer's scope, and a hand-edited id answers 404 [V].
- The requester reply arrives through the request (JD1), not as a free reply thread; it moves the request back to In review [V grounding B2].

## Acceptance

### WRQ-06-AC1: Approve creates a linked work order

- **Given** a Submitted request at a site where the planner holds `requests.triage`
- **When** the planner chooses Approve, sets a priority and a type
- **Then** a work order is created in the configured initial status, the request becomes Approved, both records link to each other, and `requests.request.converted` is written once

### WRQ-06-AC2: Decline needs a reason; ask for information uses the thread

- **Given** a request in the queue
- **When** the planner declines without a reason, then with a reason, and separately chooses "Ask for more information" with a requester-visible question
- **Then** the first is refused with an inline error, the second sets Declined with the reason visible to the requester (`requests.request.declined`), and the third sets Needs information, posts the comment on the request thread, notifies the requester, and writes `requests.request.info_requested`

### WRQ-06-AC3: Permission and tenant isolation (negative)

- **Given** a user with `requests.view` only, a planner scoped to site B, and a planner of organization B
- **When** each opens or acts on a site A request by id
- **Then** the first sees no triage actions and the server answers 403 to a forced call, the second and third receive 404 with no hint, and no state changes

### WRQ-06-AC4: Concurrent decisions

- **Given** two planners hold the same request at the same row version
- **When** one approves and then the other declines
- **Then** the second action fails with the concurrency message and shows the current status; exactly one work order exists

### WRQ-06-AC5: Phone and slow link

- **Given** a planner on a 360 px phone or tablet on a slow link
- **When** they open the queue and approve a request, and the save fails mid-way
- **Then** the queue lists without sideways scroll at 320 px, the failed action shows "Not saved" with Retry (client operation id, one work order on retry), and the typed reason is kept

## Out of scope here

The safety-flag second-review path (WRQ-09), conversion field carry-over (WRQ-13), merge and spam rules (WRQ-07), routing by category (WRQ-10, R2). Bulk approve is not offered.

## Open questions

- Age at which Needs information is flagged: admin setting, default to be set with a practitioner [U].

## Test notes

backend: state table, row-version conflict, decline-reason required. api: permission and 404 across sites and organizations, one audit event per transition. e2e (@phone): queue at 320 px, approve and retry. Isolation suite and negative control for `work_request`.
