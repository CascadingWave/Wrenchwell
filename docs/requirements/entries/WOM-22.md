---
id: WOM-22
title: "Part not in the catalogue added once and flagged for review (placeholder seam)"
module: "Work orders (WOM)"
priority: Should
phase: run3
slice: S2
status: Closed
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-22; cmms-business-requirements.md line 79; Architecture Addendum v1 D15; round R5"
parent: "Row: 'A part not in the catalogue can be added once and is flagged for review.' Depends on WOM-21 and WOM-18."
decisions: ["D15", "Q8", "INV-17"]
owner-overlap: "WOM-22 owns the one-off line and its review flag on the order; the parts master review queue (Module D, Run 5) owns matching and INV-17 rules"
screens: ["scr-wom-execute", "scr-wom-detail"]
components: []
---

# WOM-22 - Non-catalogue part (partial by design)

## Requirement

Source row text (grounding_B1.md, WOM-22): "A part not in the catalogue can be added once and is flagged for review." Priority Should, phase 1a-S, evidence SME:GH. Decisions: Q8 GH (one-off flagged for review); INV-17 (unreviewed part on a safety or process critical asset).

PARTIAL BY DESIGN. No parts master exists until Run 5 (Module D). In Run 3, a part line on `work_order_part_line` (see WOM-21) may be marked 'not in catalogue': free-text description, quantity, and a `needs_review` flag set automatically. There is no catalogue to search or match against, no review queue and no INV-17 enforcement; the seam leaves the item reference empty and the flag set so that Run 5 can build the review queue from flagged lines. The row is not fully satisfied until Run 5; the entry is recorded as partial.

Reuse status: NET-NEW flag on the placeholder line (grounding_A section 1: no parts code; found by parts.?used). The review queue and matching are Module D (NET-NEW, Run 5). Screens: the add-part control on scr-wom-execute and the parts tab on scr-wom-detail. Permission area: work_orders (edit).

Decision: a one-off typed description is checked against earlier one-off descriptions on the same tenant (case and spacing insensitive) and the user is offered the earlier line text to reuse, to limit the same one-off typed ten ways. Decision: on an asset with the safety flag (`asset.SafetyCritical`), a one-off line is allowed but shows a warning banner 'Unreviewed part on a safety-flagged asset' and is audited; hard enforcement waits for INV-17 in Run 5.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: the same one-off typed ten ways becomes ten parts; search by description before creating [V grounding_B1 WOM-22].
- Walter Fontaine [SME]: an unreviewed part on lifting equipment needs a recorded approval; Run 3 records the warning, the approval is Run 5 [V grounding_B1].
- Rosalie Thibodeaux [INF]: the one-off add must not block finishing the job.
- Priya Nair [INF]: free text is length-capped and shown escaped.

## Acceptance

### WOM-22-AC1: One-off part flagged

- **Given** a technician on an In progress order
- **When** they add a part that is not in any catalogue with a description and quantity
- **Then** the line appears flagged 'needs review', and one audit event workorders.partline.flagged_for_review is written with actor and time

### WOM-22-AC2: Reuse an earlier one-off (SME edge)

- **Given** an earlier one-off line described 'Hydraulic hose 3/8 x 24'
- **When** the technician types 'hydraulic hose 3/8 x 24 ' with different case and trailing space
- **Then** the earlier text is offered for reuse, and choosing it adds the line with the same description rather than a new variant

### WOM-22-AC3: Safety-flagged asset warning

- **Given** an order on an asset with the safety flag
- **When** an unreviewed one-off line is added
- **Then** the line saves with a visible warning 'Unreviewed part on a safety-flagged asset', the audit event carries the asset flag, and no hard stop applies in Run 3

### WOM-22-AC4: Permission and isolation (negative)

- **Given** a Read-only/Auditor and a user of organization B
- **When** the auditor tries to add the line and organization B requests it by id
- **Then** the auditor is refused (403), organization B gets 404, and no line is created; free text over the cap is refused with an inline message

### WOM-22-AC5: Phone, 320 px

- **Given** a technician on a 320 px screen
- **When** they add a one-off part on a failing connection
- **Then** the entered text is kept, the screen says it was not saved, and retry stores exactly one line

## Out of scope here

Matching to a catalogue part, the storeroom review queue, INV-17 enforcement (Run 5).

## Open questions

- Length cap for the one-off description (lean: 200 characters).

## Test notes

backend: flag set on creation, duplicate-description lookup. api: 403/404, length cap. isolation: shares `work_order_part_line` class. Traceability: mark WOM-22 partial.
