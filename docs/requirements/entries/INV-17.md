---
id: INV-17
title: "Part not in the catalogue: added once, flagged for review, approval on critical assets"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-17; Runs/Run5/work/grounding_B.md row INV-17; Architecture Addendum Run 5 D12, D8; PR03 5.6"
parent: "INV-17 (Module D, Should, 1a-S). Evidence SME:GH; PR03 5.6. Round R2. WOM-22 is covered here and referenced, not re-opened."
decisions: ["Addendum D12", "Addendum D8", "Addendum D23", "A19"]
owner-overlap: "WOM-22 (Module A: part not in the catalogue added once, flagged), WOM-21 (structured line), INV-03 (suitability), AST-11/12 (safety-critical and process-critical), WOM-04 (closeout transition guard), INV-01 (create a part)"
screens: ["scr-wo-parts-panel", "scr-prt-review"]
components: ["non-catalogue-line-dialog", "parts-review-queue", "recorded-approval-dialog"]
---

# INV-17 - Part not in the catalogue

## Requirement

Full source text (Module D, controlling): "A part not in the catalogue can be added once to a work order and is flagged for review (WOM-22). On a **safety-critical or process-critical asset** (AST-11, AST-12), an unreviewed part needs a **recorded approval** by a named role before it is issued or the work order is closed (PR03 5.6)."

Source: SME:GH; PR03 5.6. Open: none. Priority Should (phase 1a-S), slice S4, round R2.

Screens: scr-wo-parts-panel (add a non-catalogue line; "needs review" badge; the recorded-approval prompt), scr-prt-review (the "Parts to review" queue: link to an existing part, create a part from the line, or dismiss with a reason). Menu: Parts group, item "Parts to review". Permission areas: work_orders.execute or work_orders.edit to add the line; inventory.edit (review: link, create, dismiss; create also needs inventory.create); approval needs inventory.override (a sensitive action, D23) held by a person other than the one who added the line.

Design (D12): the existing line columns `non_catalogue` and `review_flag` (CHECK `NOT non_catalogue OR review_flag`) carry the flag. "Added once" means a one-off: the line is free text, never creates stock, never reserves, and is listed once in the review queue. Resolution is one of: Linked (line gets `part_id`, `non_catalogue` and `review_flag` cleared), Created (a part is created from the line and linked), Dismissed (kept as a non-catalogue line, reason recorded, drops out of the queue). A review state column (open, linked, created, dismissed) records which [INF; the Developer names the column]. Lines on a CLOSED order are sealed (`tg_work_order_child_sealed`): the review decision is recorded without altering the line's description, quantity or cost (a decision record or review columns outside the sealed set; the Developer decides and records the fork).

Reuse status:
- REUSE: `work_order_part_line.non_catalogue` and `review_flag` and the suggest-by-description search (`Modules.Work/WorkOrderPartLines.cs`, suggest min 2 chars, take 10; CSE-25 at `:123` fixed in the same rewrite); `app.work_order_part_line` seal trigger `tg_work_order_child_sealed` (M039:252); the closeout transition guard in `Modules.Work/CloseoutService.cs` (WOM-04) for the close-time check; `wo-parts.ts` add dialog (`FE/features/work-orders/wo-parts.ts`) [V grounding_A section 1.1].
- NET-NEW: the "Parts to review" queue and screen, link, create and dismiss actions, the recorded approval, the closeout guard rule for critical assets. The safety-critical flag on assets (AST-11, protected attribute, Run 1) and process-critical (AST-12, pack flag) are read through Assets.Contracts; whether the core exposes them as readable attributes is [U], and the Developer records the finding; absent flag is treated as false.

Audit events (registry): `inventory.review.linked`, `inventory.review.created`, `inventory.review.dismissed`; the line add keeps existing `workorders.partline.added`; the recorded approval is `inventory.stock.override` with kind `unreviewed_part_approval` and the approver and reason ; the review outcome (linked, created or dismissed, including on sealed lines as a correction record, never an edit) is also written as `inventory.review.decided` (amendment A1).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: a free-text part must never turn into a phantom item that no one reviews; the queue is how it becomes a real part or is closed out [V grounding_B row INV-17 failure modes].
- Walter Fontaine [SME]: on a safety-critical or process-critical asset, an unreviewed part is a recorded decision by a named role, not the technician's say-so, and never the same person who added it [V grounding_B; PR03 5.6].
- Rosalie Thibodeaux [SME]: the technician must still be able to write down what they used at the machine; blocking the add on a phone would make them stop recording [INF].
- Colette Landry [SME]: the closeout guard is where it bites: an order for a critical asset cannot close with an unreviewed, unapproved part on it [INF].
- Duplicate ad hoc parts that should merge into the master: the queue shows "same text on N other lines" and offers to link them together [INF].
- Which role is "the named role": lean (orchestrator default, to confirm) holders of inventory.override (Supervisor and Administrator baselines).

## Acceptance

### INV-17-AC1: Add a non-catalogue part once (happy path)

- **Given** an In progress order and a technician with work_orders.execute, at 320 px
- **When** they add "Teflon tape, 1/2 in" that is not in the catalogue
- **Then** the line saves as non-catalogue with the review flag, shows "Needs review", no reservation and no ledger row exist, `workorders.partline.added` is audited, and the line appears in the Parts to review queue once

### INV-17-AC2: Link to an existing part

- **Given** a queue row and a storeroom user with inventory.edit
- **When** they link it to the existing part PTFE-TAPE-12
- **Then** the line gets the part id, `non_catalogue` and the review flag clear, the row leaves the queue, `inventory.review.linked` is audited, and the suitability check (INV-03) is applied for the line's asset class (a refusal blocks the link with the reason)

### INV-17-AC3: Create a part from the line

- **Given** a queue row
- **When** the user chooses Create, supplies part number, base unit and category
- **Then** a part is created (INV-01 rules: unique part number among live rows), the line is linked, `inventory.review.created` is audited, and a duplicate part number is refused

### INV-17-AC4: Dismiss with a reason

- **Given** a queue row
- **When** the user dismisses it with a reason
- **Then** the line stays non-catalogue, leaves the queue, `inventory.review.dismissed` is audited with the reason; a dismissal without a reason is refused

### INV-17-AC5: Duplicate text is grouped

- **Given** the same normalised text on three lines of different orders
- **When** the queue is opened
- **Then** it shows each line with a "same text on 2 other lines" hint and offers to apply one link or one created part to the group; a group action records one audit event per line

### INV-17-AC6: Critical asset needs a recorded approval before issue (negative)

- **Given** an asset flagged safety-critical (or process-critical) and a non-catalogue line on its order
- **When** the technician tries to mark it used
- **Then** it is refused with `approval_required` until a user holding inventory.override, who is not the person who added the line, records an approval with a reason; the approval is audited and shown on the line

### INV-17-AC7: Closeout guard (negative)

- **Given** an order for a critical asset with an unreviewed, unapproved non-catalogue line
- **When** a user tries to close the order
- **Then** the close is refused with the reason and the line named; after a recorded approval, or a link, create or dismiss decision that satisfies the rule, the close succeeds; an order for an ordinary asset closes with the line still unreviewed

### INV-17-AC8: Approver is not the requester (negative)

- **Given** a line added by user U who also holds inventory.override
- **When** U tries to approve it
- **Then** it is refused (a different person is needed); a second override holder succeeds

### INV-17-AC9: Closed order is sealed

- **Given** a non-catalogue line on a Closed order
- **When** the line is linked in the queue
- **Then** the review decision is recorded and the queue entry resolves, but the line's description, quantity and cost are unchanged

### INV-17-AC10: Permission, scope and isolation (negative)

- **Given** a Technician without inventory.edit, a user at Site A only, and a user of organization B
- **When** the technician opens Parts to review actions, the site user acts on a Site B order's line, and B requests an A queue row by id
- **Then** the technician can view their own lines but cannot link, create or dismiss (403), the Site B line answers 404, and B gets 404 with the body of a missing record

## Out of scope here

Reservation or stock movement for a non-catalogue line (it has no stock); AI matching of text to parts; vendor purchase of the unreviewed part (INV-18); pack content for what is process-critical (Run 12).

## Open questions

- The named role for approval: lean inventory.override holders.
- Group link across orders: lean offered, per-line audit.

## Test notes

unit: text normalisation for grouping. integration: queue actions, closeout guard, approver differs, sealed order, isolation class touching the new review columns or table. structural: audit names registered; no literal role names in code (permission verbs only). E2E: add line at 320 px (`@phone`) and queue actions on desktop.

## Closure

Resolved in Run 5 R2: Parts to review queue (Open, Decided) with Link to part, Create part and Dismiss with a reason; inventory.review.decided on every decision (A1); a sealed order gets a part_line_review correction record and the line is never edited (K212); a safety-critical line is decided by a person other than the one who entered it. NOT built by domain rule 5: the close-block of an unapproved critical line (SF-R5-12). Evidence: R2ReviewTests, run5-r2 E2E. Disposition: resolved, live-verified.
