---
id: WOM-58
title: "@mention a user or role, notified in-app and by email"
module: "Work orders (WOM), Module J"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-58; cmms-business-requirements-J-competitive-gap-additions.md line 18; Architecture Addendum v1 D11, D13; grounding_B2.md section 4; round R5"
parent: "WOM-57 (comment service). Roadmap E4."
decisions: ["D11", "D13", "JD1", "R-8"]
owner-overlap: "WOM-58 owns mention resolution and mention notices; WOM-33 owns the notification channels and preferences; WOM-57 owns the comment"
screens: ["scr-cmt-thread", "scr-wom-detail"]
components: []
---

# WOM-58 - @mention

## Requirement

Source row text (grounding_B1.md, WOM-58): "A comment can @mention a user or role; the mentioned person and the assignee are notified through the existing channels (in-app and email; push is 1b (PLT-27, MOB-14), so technicians get email and in-app only in the first release, disclosed in release notes). The mention list offers only users who can already view that record. Per-user notification preferences and a rate limit apply". Priority Should, phase 1a-S, evidence CR-01; PR02 Priya, Rosalie; PR03 1.2; open-question cell JD1.

Reuse status: NET-NEW `comment_mention` (comment, mentioned user or role, resolved snapshot, notified_at) and a server-side typeahead (grounding_A section 7: found by mention, @: nothing). REUSE: `INotifier.NotifyAsync` with a new notification type seeded in `system-seed.json` (code, default channels in-app and email; recipients resolved by the caller, grounding_A section 7), preferences and quiet hours (`Notifications/Policies.cs`), effective access checks (`EffectiveAccess.HasForSite`, `AccessContracts.cs:60-84`), audit through `IAuditWriter`.

Screens: the mention picker inside scr-cmt-thread. Permission area: comments (create) plus view on the subject record at its site.

Decision (R-8, RS): internal comment emails carry a link only, never body text; requester-visible comments may carry the first characters. Decision: a role mention expands at post time to its current members who can view the record, and the snapshot is stored; people outside site scope are never added. Decision: a mention of someone who cannot view the record is rejected at submit with a generic message that does not confirm whether that person exists. Decision: one notice per record per window per recipient (digest rule) and a per-author and per-tenant rate limit; held notices are shown in the delivery log. RS (disclosure, roles).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: the mention list must not leak names of users from other sites; the typeahead must not be usable to probe user existence [V grounding_B1 WOM-58, grounding_B2 section 4].
- Rosalie Thibodeaux [SME]: no push in this release, so a technician may not see a mention until opening the app; the release notes say so [V grounding_B1].
- Walter Fontaine [INF]: an internal comment 'this lockout was skipped' must not be copied into an email body.
- Hidden and deactivated users are not offered [V grounding_B2 section 4].

## Acceptance

### WOM-58-AC1: Only viewers are offered

- **Given** a work order at Site A and a user typing @ in the thread
- **When** the typeahead lists people
- **Then** only users with view access to the record at Site A (by role grant or team) appear, and deactivated users and people with no Site A access do not

### WOM-58-AC2: Posted mention notifies

- **Given** a comment that mentions user U and the order has assignee V
- **When** it is posted
- **Then** U and V each get an in-app notice and an email (preferences respected), the email carries a link and no body text for an internal comment, and audit events comments.comment.posted and comments.comment.mention_notified are written

### WOM-58-AC3: Forced id refused (negative)

- **Given** a request that carries the id of a user with no access to the record, or an id from organization B
- **When** the post is submitted
- **Then** the post is refused with a generic message that does not confirm existence, nothing is stored, and organization B ids answer not found

### WOM-58-AC4: Rate limit and digest (SME edge)

- **Given** one author posting many mentions in a short window
- **When** the limit is exceeded
- **Then** further notices are held and listed in the delivery log, the comment itself still saves, and a recipient gets one digest notice per record per window, not a loop

### WOM-58-AC5: Role mention snapshot (phone, 320 px)

- **Given** a technician on a 320 px screen mentioning the role Supervisor
- **When** they pick it from the list and post
- **Then** the picker rows are at least 44 px, the role expands to the supervisors who can view the record at post time, the snapshot is stored, and a supervisor added later receives nothing

## Out of scope here

Push notices (1b), SMS (decision D8), mentions of people outside the tenant, mention of external requesters.

## Open questions

- Digest window length (lean 15 minutes).

## Test notes

backend: resolution within site scope, snapshot, rate limit. api: forced id, cross-tenant. isolation: `comment_mention` isolation class. e2e (@phone): picker at 320 px.
