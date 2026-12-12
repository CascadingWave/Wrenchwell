---
id: WRQ-15
title: "Rule-based duplicate suggestions at submission (owns WRQ-05)"
module: "Requests (WRQ)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R3 (tests 33e203b, 3c5e929; code 3114b11, 55571c0, R3 close commit); integration Run3 708/708 + link limits, E2E run3-r3a, run3-r3b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Business_Requirements/cmms-business-requirements.md line 41; PR03 2.2, 6.1; decision DS3; Run 3 Architecture Addendum D3, D4"
parent: "WRQ-15 (Module A). Merged from WRQ-05 (withdrawn). Depends on WRQ-04, WRQ-07, the permission filter."
decisions: ["D3", "D4", "D12", "R-2"]
owner-overlap: "WRQ-15 is the single owner of duplicate suggestion behaviour including WRQ-05; WRQ-07 owns the link or merge it performs"
screens: ["scr-wrq-public-form", "scr-wrq-staff-add", "scr-wrq-detail"]
components: []
---

# WRQ-15 - Rule-based duplicate suggestions at submission (owns WRQ-05)

## Requirement

Full source row text (Module A line 41): "**Duplicate suggestions at submission (single owner; merged from WRQ-05, PR03 2.2)** (rule-based, not AI): when a request names an asset or location that already has an open request or work order, or similar text, the reviewer and an authenticated requester are shown the existing items they are permitted to see and can link or add information instead of creating another. Anonymous users (WRQ-02) see only a count or minimal fields, never descriptions, requester identity or internal data (WRQ-12)."

Screens: a collapsed duplicate panel on scr-wrq-public-form (anonymous: count only) and scr-wrq-staff-add (authenticated), and on scr-wrq-detail for the reviewer. Permission area: `requests` and `work_orders` view filters decide which items an authenticated user sees.

REUSE: the permission and site-scope helpers (`EffectiveAccess.HasForSite`, AssetAccess pattern) [V grounding A section 4]. NET-NEW: query service `SuggestDuplicates(asset or location, text)` using normalised token overlap only (no AI, DI3 is later), the same-contact duplicate guard (same contact, asset and text hash within 10 minutes returns the original reference).

Decision (RS: disclosure, tenant isolation): an anonymous visitor sees at most "1 or more open reports exist for this item", only when the item is inside the link scope, with no text, requester or status detail; the count is a side channel, so it is capped (R-2).
Decision: an authenticated requester sees only existing items they may view and can add information as a comment on an existing request instead of submitting.
Decision: the panel is collapsed by default and placed after the asset pick, so it adds no tap for the common case.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair and Walter Fontaine [SME]: by repeating the lookup an anonymous visitor could learn when a machine fault is fixed; hence the capped count in scope only [V grounding B2].
- Rosalie Thibodeaux [SME]: showing duplicates before the photo adds taps; collapsed by default [V].
- Marcus Delacroix [SME]: at triage the reviewer sees similar open items with "link as duplicate", which performs a WRQ-07 merge with a reason [V].
- WRQ-05 is withdrawn into this row; nothing is implemented twice [V].

## Acceptance

### WRQ-15-AC1: Authenticated requester sees permitted items

- **Given** an asset with two open work orders, one at a site the requester can view and one not
- **When** an authenticated requester picks that asset
- **Then** only the permitted item is listed, with "add information" offered, and the other is not mentioned

### WRQ-15-AC2: Anonymous sees a capped count only (negative)

- **Given** an anonymous visitor on a link whose scope covers the asset, and one on a link whose scope does not
- **When** each picks the asset
- **Then** the first sees only "1 or more open reports exist for this item", the second sees nothing; neither response contains descriptions, requester data, status or work order numbers

### WRQ-15-AC3: Reviewer links a duplicate

- **Given** a reviewer opens a new request with similar open items
- **When** they choose "link as duplicate" and give a reason
- **Then** a merge is performed through WRQ-07, `requests.request.merged` is written, and a user of another organization cannot see either item (404)

### WRQ-15-AC4: Same-contact guard

- **Given** the same contact, asset and normalised text within 10 minutes
- **When** the form is submitted again
- **Then** the original reference code is returned and no second request is created

### WRQ-15-AC5: Phone case

- **Given** a requester on a 320 px phone on a slow link
- **When** the duplicate panel loads after the asset pick
- **Then** it appears collapsed, never blocks the Submit button, and a failed fetch shows nothing rather than an error that stops submission

## Out of scope here

AI duplicate suggestions (Module I, DI3). Withdrawn WRQ-05 build (entry only).

## Test notes

backend: token overlap rule table, scope filter. api: anonymous response contains no item data, 404 across organizations. e2e (@phone): panel collapsed.
