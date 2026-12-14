---
id: PEN-35
title: "Document revisions"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R5"
status: Resolved
source: "K file row PEN-35; CG-29; F1 G4, F3 CG16; SAF-16, 17, 19, 20, 22; REC-58; grounding K5 PEN-35 (SAF-35a, 35b, 35c)"
tag: PARTIAL
decisions: ["Addendum D16", "D27", "D28", "D30", "F1 Q3 (K text)"]
owner-overlap: "AST-19 (Closed, Run 2; amended by AM-08), PEN-36 (same rules for non-asset documents), PEN-34 (permit procedure pin), PEN-40 (locations as link target), checklist safety items (existing pin by document_revision_id)"
screens: ["Document detail revisions tab (existing asset document pattern)", "Document links panel (existing pattern)"]
components: []
---

# PEN-35 - Document revisions

## Requirement

Full source text: "**Document revisions.** A document has **immutable revisions**, each with approver, effective date and a **superseded** state. One document can link to many assets and locations. A work order or procedure reference **pins a revision**; a later revision does not rewrite the pinned one. **Acceptance:** after revision 4 is approved, a work order pinned to revision 3 still shows revision 3"

## Grounding

Tag: PARTIAL. REUSE: `app.document` and `app.document_revision` with `revision_no`, `effective_date`, `superseded_at`; `AddRevisionAsync` supersedes the previous revision; pinning already exists for safety items (`document_revision_id` FK) with `NewerRevisionExists`. NET-NEW: approver and approval time, a real state, a database freeze of approved content, a many-to-many link table, pins beyond safety items.

Evidence (K5):
- `app.document` M009_DocumentsMetersReadings.generated.sql:5-26 (`owner_kind IN ('asset','asset_class')`, `current_revision_no`); `app.document_revision` :27-45; `uq_document_revision` :139.
- `Wrenchwell.Modules.Assets/Documents.cs:82` `AddRevisionAsync`, line 97 supersede loop.
- Pins: M037:299 and :583 (`document_revision_id`, FK to `app.document_revision (org_id, id)` :318, :606); `WorkOrderSafetyPanel.cs:59-61`; `StartGateContracts.cs:89` `NewerRevisionExists`; `app.work_order_safety_ack.snapshot` M038:123.
- Triggers on `document_revision` are only bump, retention guard, reject truncate, immutable keys (M009 :236-239); grant includes UPDATE and DELETE (:219): no content freeze.
- Retention seed system-seed.json:159-160 (document superseded; revision follows document).

SAF findings for this row:
- SAF-35a: AM-08 and PEN-35 treat revision history as new. AST-19 is Closed (Run 2) with superseded revisions and an effective date; the gap is approver, database immutability, links and pinning beyond safety items.
- SAF-35b: the brief names M082 and M083 for documents; they are file content clearing (`app.file_object.content_cleared_at`, `content_removed_at`). No document migration exists after M009.
- SAF-35c: revision immutability today is a service convention; ww_app may UPDATE a revision. The freeze trigger makes it a database guarantee.

## Design

All additive; new migration (number assigned at build); no applied migration is edited.
- `app.document_revision` gains `state` (draft|approved|superseded, CHECK), `approved_by`, `approved_at`. In the same migration, before the trigger exists, existing rows are backfilled: state superseded where `superseded_at` is set, otherwise approved; `approved_at = created_at`; `approved_by` stays null (legacy, shown as "approver not recorded").
- `app.document` gains `approval_required boolean NOT NULL DEFAULT false`. When false, a new revision is created approved with the uploader as approver (AST-19 behaviour unchanged). When true, a new revision is a draft until a person other than the uploader with the documents approve permission approves it (RS: roles and separation; conservative default, setting per document, audited `assets.document.approval_setting_changed`).
- Trigger `tg_document_revision_frozen`: once state is approved or superseded, `revision_no`, `file_object_id`, `effective_date`, `revision_note`, `document_id`, `approved_by`, `approved_at` cannot change (WW001, constraint named). The only allowed changes are approved to superseded and setting `superseded_at`. A draft stays editable. Deletion remains governed by the existing retention guard.
- Approving revision N+1 supersedes the previously approved revision in the same transaction (existing behaviour kept; `effective_date` stays the recorded date the revision applies from).
- New `app.document_link` (org_id, id, document_id, target_kind asset|location_node|asset_class, target_id, created_at/by, ended_at/by; unique live `(document_id, target_kind, target_id)`; no DELETE). The existing owner columns stay and count as the first link; PEN-36 adds non-asset targets through the controlled register.
- New `app.document_pin` (org_id, id, pin_kind work_order|procedure|permit_template_version, ref_id, document_id, document_revision_id, pinned_at/by, released_at/by/reason). Immutable except release. Pinning a work order picks the current approved revision at that moment. Moving a pin to a newer revision is an explicit, logged re-pin (release then new pin), never automatic, the same conservative idea as D5. Existing safety-item pins are untouched and read through the same view.
- Read contract: `GET /work-orders/{id}/documents` returns pinned revision number, file, approver, `effective_date`, `latest_approved_revision_no` and `newer_revision_exists`.
- Endpoints (area Documents, existing verbs): `POST /documents/{id}/revisions` (`Create`), `POST /documents/{id}/revisions/{n}/approve` (`Approve`), `POST /documents/{id}/links` and `.../links/{linkId}/end` (`Edit`), `POST /work-orders/{id}/documents` and `POST /document-pins/{id}/release` (existing work order edit permission, read at build), `GET /documents/{id}/links` (`View`).
- Audit: `assets.documentrevision.drafted`, `assets.documentrevision.approved`, `assets.documentrevision.superseded`, `assets.documentlink.added`, `assets.documentlink.ended`, `assets.documentpin.created`, `assets.documentpin.released`, `assets.document.approval_setting_changed`.
- Retention: `document_revision` keeps its seed (follows document). `document_link` and `document_pin` are join rows of registered parents (exemption rows with reason). A structural test proves no code path updates a frozen revision.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a technician must see the procedure revision the work order was written against, and a later revision must not silently change it [INF].
- Priya Nair [SME]: a database freeze is better than a service check, because an import or a script bypasses services [INF].

## Acceptance

### PEN-35-AC1: pinned revision stays after a later one is approved
- **Given** document "Pump P-12 lockout procedure" with approved revisions 1 to 3, work order WO-0508 pinned to revision 3 on 2026-12-01, and revision 4 approved on 2026-12-08 with effective date 2026-12-08
- **When** WO-0508 is opened on 2026-12-09
- **Then** it shows revision 3 (file, approver, effective date), `latest_approved_revision_no` 4 and `newer_revision_exists` true; revision 3 is superseded and unchanged

### PEN-35-AC2: approved content cannot be changed (negative)
- **Given** approved revision 3
- **When** a user, then a script as ww_app, tries to change its file, number, effective date or approver, and to move it back from superseded to approved
- **Then** each is refused by `tg_document_revision_frozen` (WW001) with no row changed, while a revision correction is made as a new revision 5

### PEN-35-AC3: approver separation when approval is required
- **Given** document D-31 with `approval_required` true and Hannah uploaded draft revision 2
- **When** Hannah tries to approve it, then Luis (documents approve) approves
- **Then** Hannah's attempt is refused `document_approver_must_differ`, Luis's succeeds with approver and time recorded, and revision 1 becomes superseded in the same transaction

### PEN-35-AC4: one document, many assets and locations
- **Given** a manual linked to assets PUMP-12 and PUMP-14 and to location "Boiler room"
- **When** each asset detail and the location are opened, then the link to PUMP-14 is ended
- **Then** the manual shows on all three before and on two after, the ended link row remains with who and when, and `assets.documentlink.ended` is written

### PEN-35-AC5: audit in the same transaction
- **Given** an approval that fails after the revision update (forced failure)
- **When** the transaction rolls back
- **Then** no approved revision and no `assets.documentrevision.approved` row exist; on success both exist with the same transaction time

### PEN-35-AC6: concurrency on approval
- **Given** two approvers submitting approval of draft revision 2 at the same moment
- **When** both requests run
- **Then** one succeeds, the other gets 409 `document_revision_already_approved`, and exactly one approved row and one audit row exist

### PEN-35-AC7: tenant isolation with negative control
- **Given** organization A's document, revision and pin ids, and an out-of-site user of A for an asset at another site
- **When** an organization B user and the out-of-site user request them
- **Then** both get 404 and no row is visible; NC1 and NC2 pass for `document_link` and `document_pin` in `INT/Run9`

### PEN-35-AC8: legacy rows
- **Given** the migration applied over Run 1 to 7 data
- **When** old documents are read
- **Then** current revisions read approved and replaced ones superseded, approver shows "not recorded", and no legacy revision text changed

## Resolution (Run 9 R5)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests b045fa0 (QA, before the code) and the QA fix 3b5867e; code a40422a (checkpoint), bb28c22 (M099 and the R5 backend), 40fe4c2 (screens), a34b9c5 (disclosed amendments K690, K691).
- Suites: unit 2211/2211; structural Run9RoundR5 91/101 red -> 101/101, regression slices 227/228 then 118/118 after the openapi regeneration; integration R5 119/119 red -> 119/119 (isolation 60/60 after the QA fix), Permit|StartGate|Checklist 215/216 (the same test), Document|Asset 269/269, Location|Timeline 86/86, Reminder|Notification 50/50, Report|Kpi|Compliance 155/155, Isolation 1465/1466 then K690 (23/23), Run9.R3|R4|R4Fix|R5 341/341; frontend R5 specs 20 red -> 20/20, full 1999/1999; ng build initial 599.00 kB of 600 kB; E2E run9-r5 first pass 3/3, then 3/3 twice, route sweep 2/2 (staff 104/112, operator 10/11, 0 errors), run9-r1..r4 + assets-r4 + locations-r4 18/18; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Permits, holds, documents and the mothballed status are RS for Owner (Gate 5: K532-K545, K667-K691). Several screens are API-only in R5 (finding R9-F19). The orchestrator closes after merge.
