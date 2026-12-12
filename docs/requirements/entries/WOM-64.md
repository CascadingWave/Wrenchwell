---
id: WOM-64
title: "Comment on a closed regulated work order is appended and does not alter the sealed record"
module: "Work orders (WOM), Module J"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-64; cmms-business-requirements-J-competitive-gap-additions.md line 21; Architecture Addendum v1 D10, D11; grounding_B2.md section 4; round R5"
parent: "WOM-30 (closed orders are locked; addenda). WOM-57 (comment service)."
decisions: ["D10", "D11", "PR03 3.7"]
owner-overlap: "WOM-64 owns comments on sealed orders; WOM-30 owns the seal and addenda; WOM-49 owns retention"
screens: ["scr-cmt-thread", "scr-wom-detail"]
components: []
---

# WOM-64 - Comments on a sealed record

## Requirement

Source row text (grounding_B1.md, WOM-64): "A comment added to a closed regulated work order is appended and time-stamped; it does not alter the sealed record, its signatures or its audit chain". Priority Should, phase 1a-S, evidence PR02 Walter; 21 CFR 11.10(e) audit-trail principle (a design principle, not a compliance claim); PR03 3.7.

Reuse status: REUSE the freeze pattern for terminal states (`app.tg_custody_returned_freeze` in `Wrenchwell.Data/Migrations/Sql/M028_Custody.sql`, copied from `tg_transfer_completed_freeze`, M008) which seals the order row; because a comment is a separate `comment` row the order row, its signatures and the audit chain are untouched. REUSE the audit chain (`Modules.Audit/AuditWriter.cs`; chain verify). NET-NEW: the rule that a closed regulated order accepts new comments but no edits, and the visual separation on the detail screen.

Screens: scr-cmt-thread shown below the sealed content on scr-wom-detail, in its own section. Permission area: comments (create; edit disabled on sealed subjects).

Decision (RS, audit): on a Closed order at a regulated closeout level a comment may be added by a user holding comments.create and view of the order; edit is disabled; hide stays available to moderators (audited). Decision: such a comment is labelled 'Comment (not an addendum)' and is never counted as a correction; the correction path is the addendum (WOM-30). The words 'compliant' and 'certified' are not used.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a comment must not be mistaken for an addendum that corrects the record [V grounding_B1 WOM-64].
- Walter Fontaine [INF]: the sealed content, signatures and the audit chain verification must be unchanged after the comment is added.
- Priya Nair [INF]: comments on sealed records still obey visibility rules (internal by default).
- Marcus Delacroix [INF]: a comment must not change the order's row version or KPI timestamps.

## Acceptance

### WOM-64-AC1: Appended and time-stamped

- **Given** a Closed order at a regulated closeout level
- **When** a permitted user adds a comment
- **Then** the comment appears with author and server time in its own section apart from the sealed content, and one audit event comments.comment.posted is written

### WOM-64-AC2: Seal and chain unchanged

- **Given** the same order before and after the comment
- **When** the order row version, the signatures and the audit chain verification are compared
- **Then** the order row version is identical, the signatures are identical, and chain verify still passes

### WOM-64-AC3: Edit and permission refused (negative)

- **Given** the author, a user without comments.create, a Read-only/Auditor, and a user of organization B
- **When** the author tries to edit, the other two try to add, and organization B reads the order
- **Then** edit is refused on a sealed subject, adding is refused (403), organization B gets 404, and no row changes

### WOM-64-AC4: Not mistaken for an addendum (SME edge)

- **Given** a sealed order with one addendum and one comment
- **When** the detail screen is viewed or printed
- **Then** the addendum is labelled 'Addendum' with its reason and the comment is labelled 'Comment (not an addendum)', and neither is shown inside the sealed block

### WOM-64-AC5: Phone, 320 px

- **Given** a user on a 320 px screen on a sealed order with a failing connection
- **When** they post a comment and the save fails
- **Then** the text is kept with 'Not saved' and Retry, one comment exists after the retry, and the sealed block is not editable

## Out of scope here

Addenda (WOM-30), reopen (WOM-31), comments on assets (R-9).

## Open questions

- Whether comments on a sealed record should notify the verifier; lean: only through mentions.

## Test notes

backend: sealed subject rule, row version unchanged. api: 403/404, edit refused. audit: chain verify before and after. Structural: freeze trigger leaves `comment` writable.
