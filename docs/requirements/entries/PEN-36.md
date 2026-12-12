---
id: PEN-36
title: "Controlled document register for non-asset documents"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R5"
status: Resolved
source: "K file row PEN-36; CG-29; F6 HG3; HCF-34, 35, 36; grounding K5 PEN-36 (SAF-36a, 36b)"
tag: PARTIAL
decisions: ["Addendum D16", "D27", "D28", "D30"]
owner-overlap: "PEN-35 (hard dependency, same revision rules), PMS-22 (reminder_log), AST-19, document category config list"
screens: ["Controlled documents list and detail (existing document list and detail pattern, lazy admin route)"]
components: []
---

# PEN-36 - Controlled document register for non-asset documents

## Requirement

Full source text: "**Controlled document register for non-asset documents.** The same revision rules (PEN-35) apply to documents not tied to an asset (plans, policies), with owner and review date and a reminder (PMS-22). Workaround: attach to the site"

## Grounding

Tag: PARTIAL. REUSE: the document and revision tables, the category config list, the Documents permission area, the reminder claim table. NET-NEW: a register row with owner and review date, a non-asset document owner kind, a review reminder.

Evidence (K5):
- `app.document.owner_kind IN ('asset','asset_class')` with `asset_id` or `asset_class_id` (M009 generated :8-10); a document needs `category_value_id` (config list "document category", `Documents.cs`).
- `Areas.Documents` used in `DocumentService.ListAsync` (`guard.ViewAsync(assetId, Areas.Documents, ...)`).
- `reminder_log.item_type` has no document value (M066:27); the claim pattern is `InsuranceReminders.cs:87-89`.
- No owner or review date columns anywhere on documents.

SAF findings for this row:
- SAF-36a: the K workaround "attach to the site" is not possible today because owner kind allows only asset or asset class.
- SAF-36b: HCF-34 to 36 and F6 HG3 are cited, none is a code row, and F6 is not built.
- Design note: K5 suggested columns on `app.document`; Addendum D16 rules a separate `controlled_document` register, which this entry follows (D16 is binding).

## Design

New migration (number assigned at build), additive:
- `app.document.owner_kind` CHECK widened with `register` (drop and re-add NOT VALID then VALIDATE; the owner-shape CHECK is read from the catalog and relaxed only so that a register document has neither asset id nor asset class id). A register document uses the same `app.document_revision` rules, freeze trigger, approval and pins as PEN-35.
- New `app.controlled_document` (composite PK; UUIDv7; FORCE RLS; no DELETE): `document_id` (unique), `site_id` nullable (null = organization wide), `document_type_value_id` (config list "controlled document type", admin defined, no shipped pack values), `owner_user_id` NOT NULL, `review_interval_months`, `review_due_on date NOT NULL`, `last_reviewed_on`, `last_reviewed_by`, `status` active|retired, `retired_at/by`.
- Review action: `POST /controlled-documents/{id}/review` records the person and date and sets `review_due_on = reviewed_on + interval`. An overdue review is only reported, never blocks reading.
- Reminders: widen `reminder_log_item_type_check` with `controlled_document` (and `Run4PmGeneration.cs:126`); new `ControlledDocumentReminderJobs` claims each lead time from rule `documents.review_reminder_days` (default 30 and 7 days) with `ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING`; notice goes to the owner, then escalates to the Documents administer holders on the due date. Shared widening note as in PEN-34.
- Endpoints (area Documents): `GET /controlled-documents` (`View`), `POST /controlled-documents` (`Create`: creates the document, revision 1 and the register row in one call), `POST /controlled-documents/{id}/review` (`Edit`), `POST /controlled-documents/{id}/retire` (`Administer`), `PUT /controlled-documents/{id}/owner` (`Edit`). Org-wide rows use `.OnAllSites()`; a row with a site follows the site scope (out-of-site user: 404).
- Audit: `assets.controlleddocument.registered`, `assets.controlleddocument.reviewed`, `assets.controlleddocument.retired`, `assets.controlleddocument.review_reminder_sent`.
- Retention: record type `controlled_document` (event retired, purge false); the table token for the audit coverage test is `controlleddocument` (add to `EntityMap` if the scan needs it).
- Screen: one list and one detail on existing list/detail patterns in the lazy documents route, with an Overdue review filter; no novel design.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a policy with no named owner and no review date is what an auditor finds first; the register makes both mandatory [INF].
- Raymond Guidry [SME]: the overdue-review list should be one filter, not a report project [INF].

## Acceptance

### PEN-36-AC1: register a non-asset document with owner and review date
- **Given** Imani with Documents create at the Lafayette Plant (America/Chicago)
- **When** she registers "Emergency evacuation plan" as type Plan, owner Luis, interval 12 months, first review due 2027-06-30, with revision 1 approved
- **Then** the register shows it with owner and due date, revision rules of PEN-35 apply (revision 2 supersedes 1 and a frozen revision cannot be edited), and `assets.controlleddocument.registered` is written

### PEN-36-AC2: review reminder fires once per lead time
- **Given** review due 2027-06-30 and lead times 30 and 7
- **When** the job runs on 2027-05-31 twice and on 2027-06-23, the latter with two workers at once
- **Then** owner Luis gets one notice on 2027-05-31 and one on 2027-06-23, no duplicate claim exists in `app.reminder_log`, and each writes `assets.controlleddocument.review_reminder_sent`

### PEN-36-AC3: review resets the due date (and refusal without an owner)
- **Given** a document reviewed on 2027-06-20
- **When** Luis records the review, and separately a create call omits the owner
- **Then** the next due date is 2028-06-20 and `assets.controlleddocument.reviewed` is written; the create without an owner is refused 422 `controlled_document_owner_required` and nothing is stored

### PEN-36-AC4: site scope and tenant isolation with negative control
- **Given** a register row tied to the Lafayette Plant, a user of organization A scoped to another site, and an organization B administrator
- **When** each requests the row id and lists the register
- **Then** both get 404 for the id and the list never includes it; NC1 and NC2 pass for `controlled_document` in `INT/Run9`

### PEN-36-AC5: retire keeps history
- **Given** an active controlled document with three revisions
- **When** an administrator retires it
- **Then** status is retired, reminders stop, all revisions stay readable and frozen, no row is deleted, and `assets.controlleddocument.retired` is written in the same transaction

### PEN-36-AC6: asset documents are not changed
- **Given** an existing asset manual
- **When** the migration is applied and the manual is read
- **Then** it behaves as before and does not appear in the register

## Resolution (Run 9 R5)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests b045fa0 (QA, before the code) and the QA fix 3b5867e; code a40422a (checkpoint), bb28c22 (M099 and the R5 backend), 40fe4c2 (screens), a34b9c5 (disclosed amendments K690, K691).
- Suites: unit 2211/2211; structural Run9RoundR5 91/101 red -> 101/101, regression slices 227/228 then 118/118 after the openapi regeneration; integration R5 119/119 red -> 119/119 (isolation 60/60 after the QA fix), Permit|StartGate|Checklist 215/216 (the same test), Document|Asset 269/269, Location|Timeline 86/86, Reminder|Notification 50/50, Report|Kpi|Compliance 155/155, Isolation 1465/1466 then K690 (23/23), Run9.R3|R4|R4Fix|R5 341/341; frontend R5 specs 20 red -> 20/20, full 1999/1999; ng build initial 599.00 kB of 600 kB; E2E run9-r5 first pass 3/3, then 3/3 twice, route sweep 2/2 (staff 104/112, operator 10/11, 0 errors), run9-r1..r4 + assets-r4 + locations-r4 18/18; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Permits, holds, documents and the mothballed status are RS for Owner (Gate 5: K532-K545, K667-K691). Several screens are API-only in R5 (finding R9-F19). The orchestrator closes after merge.
