---
id: WOM-59
title: "Comments are part of the record: author, time, audited edits, hide not delete"
module: "Work orders (WOM), Module J"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-59; cmms-business-requirements-J-competitive-gap-additions.md line 19; Architecture Addendum v1 D11, D18; grounding_B2.md section 4; round R5"
parent: "WOM-57 (comment service)."
decisions: ["D11", "D18", "PR03 6.5"]
owner-overlap: "WOM-59 owns comment integrity; WOM-49 owns retention and legal hold; WOM-30 owns the audit-trail conventions of the order"
screens: ["scr-cmt-thread", "scr-wom-detail"]
components: []
---

# WOM-59 - Comment integrity

## Requirement

Source row text (grounding_B1.md, WOM-59): "Comments are part of the record: author, time and organization are stored; an edit keeps the prior text in the audit trail; a delete hides the comment and never removes it; comments follow retention and legal hold". Priority Should, phase 1a-S, evidence CR-01; PLT audit chain, retention; PR02 Walter; PR03 6.5.

Reuse status: NET-NEW edit and hide fields on `comment` (edited_at, hidden_at, hidden_by, hide_reason, row version). REUSE: the audit writer and hash chain (`Modules.Audit/AuditWriter.cs`; edits store prior text in OldValue), the no-delete rules (`DeleteGuardMiddleware`, `Api/Infrastructure/DeleteGuard.cs:17`, and trigger `platform.tg_reject_delete`), row-version concurrency (412), and the retention catalog (`rules.record_type` entries in `system-seed.json`; add `comment` as a record type, PEN-13 form) with legal hold via the existing Retention module.

Screens: scr-cmt-thread (edit, hide actions, 'edited' and 'hidden' markers). Permission area: comments (edit own, administer, comments.administer to hide another's).

Decision (RS, audit and retention): the author may edit within an admin-set window (default 15 minutes), after that edits are refused; every edit stores prior text in the audit trail and shows an 'edited' marker. Decision: hide requires a reason; staff see 'Comment hidden' with who and when; the original stays in storage; there is no physical delete endpoint. Decision: a permitted auditor sees hidden comments with a label.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: hidden comments must still be visible to a permitted auditor [V grounding_B1 WOM-59].
- Walter Fontaine [INF]: author, time and organization are stored on the row, and the author name is a snapshot, not a link that changes when a profile is renamed.
- Priya Nair [INF]: hiding a requester-visible comment removes it from the requester view and API immediately.
- Marcus Delacroix [INF]: moderators who hide others' comments are limited to comments.administer holders and their action is audited.

## Acceptance

### WOM-59-AC1: Edit keeps prior text

- **Given** an author's comment within the edit window
- **When** they edit it twice
- **Then** the thread shows the latest text with an 'edited' marker, the audit trail holds both prior texts via comments.comment.edited, and the row version increased

### WOM-59-AC2: Hide, never remove

- **Given** a comment, and a user with comments.administer
- **When** they hide it with a reason
- **Then** staff see 'Comment hidden' with who, when and reason, the row and its attachments remain in storage, one audit event comments.comment.hidden is written, and no endpoint can delete it (DELETE answers refused)

### WOM-59-AC3: Edit refused after the window or by someone else (negative)

- **Given** a comment older than the edit window, a second user, a Read-only/Auditor and a user of organization B
- **When** each tries to edit or hide it
- **Then** each is refused (403 or 404 for organization B), nothing changes, and the refusal is not silent in the UI

### WOM-59-AC4: Legal hold and auditor view (SME edge)

- **Given** a legal hold placed on the work order record type or the order
- **When** retention would otherwise apply and an auditor opens the thread
- **Then** comments are held with the record, a purge cannot remove them, and the auditor sees hidden comments with a 'hidden' label and the audit trail of edits

### WOM-59-AC5: Phone, 320 px

- **Given** a user on a 320 px screen editing a comment on a failing connection
- **When** the save fails
- **Then** the edit text is kept with 'Not saved' and Retry, a concurrent edit gives the standard conflict banner (412), and no page scrolls sideways

## Out of scope here

Moderation workflow beyond hide, bulk hide, export of comments (audit packet is the platform export).

## Open questions

- Edit window default (lean 15 minutes, admin-set).

## Test notes

backend: edit and hide rules, retention registration. api: DELETE refused, 403/404. isolation: shares `comment` class. audit: prior text present.

## Closure note (2026-11-04, ruling taken at the lean)

The edit audit event stores hashes and lengths of the prior and new text, not the prior text itself (Gate 4 fix F145, CSE-3); the prior text is kept in the comment revision rows and is readable only by comment administrators. The acceptance text above that says the earlier text is kept in the audit is satisfied by the revision rows, not by the audit event payload.
