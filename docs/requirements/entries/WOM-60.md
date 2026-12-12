---
id: WOM-60
title: "Comment is internal or visible to the requester; internal default on safety-flagged items"
module: "Work orders (WOM), Module J"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-60; cmms-business-requirements-J-competitive-gap-additions.md line 20; Architecture Addendum v1 D4, D11; grounding_B2.md section 4; round R5"
parent: "WOM-57 (comment service); WRQ-08 (requester status); WRQ-02 (link/QR requesters)."
decisions: ["D11", "D3", "D4", "JD1", "R-1", "R-11", "R-17"]
owner-overlap: "WOM-60 owns comment visibility; WRQ-08 owns the requester status page; E4-COMMENTS owns the request-side reply path"
screens: ["scr-cmt-thread", "scr-wom-detail", "scr-wrq-public-status"]
components: []
---

# WOM-60 - Comment visibility

## Requirement

Source row text (grounding_B1.md, WOM-60): "A comment is marked internal or visible to the requester; external requesters see only visible comments and cannot see internal ones. Default is internal on safety-flagged items". Priority Should, phase 1a-S, evidence CR-01; WRQ external requesters; PR02 Walter; open-question cell JD1 (accepted: external requesters read visible comments only; replies go through the request itself).

Reuse status: NET-NEW `visibility` column on `comment` (internal, requester_visible). REUSE: the requester status path built for WRQ-08 (reference code plus emailed token, Addendum D4, generic answer on wrong code, rate limited) which shows only requester-visible fields and visible comments; the safety flag on the order (WOM-08, `asset.SafetyCritical` via R1).

Screens: visibility toggle in scr-cmt-thread; requester view on scr-wrq-public-status; staff view on scr-wom-detail. Permission area: comments (create; visibility change by author or a planner), requests/work_orders view.

Decision (R-11, RS disclosure): internal is the default for every staff comment, not only safety-flagged ones; visible is an explicit choice, except 'ask for information' which is visible by definition. Decision: on a safety-flagged item the default stays internal and changing to visible needs an explicit confirm. Decision: a comment can go internal to visible only by its author or a planner, audited (comments.comment.visibility_changed); once shown to the requester it cannot go back to internal except by hide (audited). Decision: requester-visible requires the record to have a requester. A no-account requester reads through the expiring token link of WRQ-08. RS.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: changing a comment from internal to visible later must be audited; a no-account requester needs an expiring token link [V grounding_B1 WOM-60].
- Walter Fontaine [SME]: internal comments are excluded from requester paths and from every API response to the requester; the audit packet includes them with visibility labelled [V grounding_B2 section 4].
- Priya Nair [INF]: the requester API must filter on the server, not hide in the browser.
- On conversion (WRQ-13) visibility is copied and never widened [V grounding_B2 section 4].

## Acceptance

### WOM-60-AC1: Requester sees visible comments only

- **Given** a request with one internal and one requester-visible comment
- **When** the requester opens scr-wrq-public-status with a valid reference code and emailed token
- **Then** only the visible comment appears, and the internal one is absent from the page and from every API response

### WOM-60-AC2: Safety-flagged default

- **Given** a safety-flagged work order
- **When** a staff member opens the composer
- **Then** visibility defaults to internal, and switching to requester-visible requires an explicit confirm step before posting

### WOM-60-AC3: Wrong code or other organization (negative)

- **Given** a wrong reference code, an expired token, and a staff user of organization B
- **When** each tries to read the comments
- **Then** the first two get the one generic answer with no hint, the rate limit applies, and organization B gets 404

### WOM-60-AC4: Visibility change audited (SME edge)

- **Given** an internal comment by author A
- **When** A changes it to requester-visible, and later a planner tries to make it internal again
- **Then** the first change is audited with comments.comment.visibility_changed, the reverse change is refused (only hide is allowed), and a hidden visible comment disappears from the requester view immediately

### WOM-60-AC5: Phone, 320 px

- **Given** a requester on a 320 px screen with a slow link
- **When** they open the status page
- **Then** the visible comments render without sideways scroll, a failed load shows a retry, and no internal text is ever present in the cached page

## Out of scope here

Requester replies (E4-COMMENTS), email text rules (WOM-58), per-comment recipient lists.

## Open questions

- None beyond the accepted JD1 and ruling R-1 (code plus emailed token).

## Test notes

backend: visibility rules and filter on the requester path. api: server-side filtering, generic answers. isolation: shares `comment` class. e2e (@phone): public status page.
