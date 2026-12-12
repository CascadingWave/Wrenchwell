---
id: INV-04
title: "Hazardous flag with a linked safety data sheet"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-04; Runs/Run5/work/grounding_B.md row INV-04 and A1; Architecture Addendum Run 5 D9; REG 1910.1200(g)(8)"
parent: "INV-04 (Module D, Should, 1a-S). Evidence REG 1910.1200(g)(8); SAF-08 (pack hook); SME:WF; PR03 1.1, 8.8. Round R2."
decisions: ["Addendum D9", "ruling A1 (online only)", "Addendum D26"]
owner-overlap: "INV-01 (part master), INV-08 (scan opens the part, R1), INV-15 and WOM-21 (hazard banner on the parts panel), SAF-08 and SAF-64 (pack hooks, not built)"
screens: ["scr-prt-form", "scr-prt-detail", "scr-wo-parts-panel"]
components: ["hazard-banner", "sds-link", "part-attachments"]
---

# INV-04 - Hazardous flag with a linked safety data sheet

## Requirement

Full source text (Module D, controlling): "**Hazardous flag with a linked safety data sheet**, viewable at the point of work. **1a:** in a web browser, online. **1b:** offline."

Source: REG 1910.1200(g)(8); SAF-08 (pack hook, Module F not drafted); SME:WF; PR03 1.1, 8.8. Open: none. Priority Should (phase 1a-S), slice S4, round R2.

Phase note (A1): the older phase-assignment row says "viewable offline"; Module D controls: this build is web, online only. Offline cache of the sheet is Run 8 and is not built here. Typed entry and the phone browser are the point of work.

Screens: scr-prt-form (hazard flag, SDS upload and replace), scr-prt-detail (current sheet, history), scr-wo-parts-panel (hazard banner and SDS link on a part line and in the issue step; the sheet is viewable BEFORE the part is issued). Permission area: inventory (edit to flag and upload; view to read the sheet); a technician reads it through inventory.view and the work order panel.

Design (Addendum D9): `hazardous` bool on `part`; link table `part_attachment` (org_id, id, part_id, file_id, kind sds | photo | other, current bool, superseded_at, added_by) over `IFileService`. Exactly one current SDS per part; a new upload supersedes the old one, which stays as history. Allowed content types come from rule data (PDF or image), never code literals. Reads go through the existing authorised download; no public URL.

Reuse status:
- REUSE: `IFileService.StoreAsync / StoreUploadAsync / ReadAsync` and `IFileStore` (`Modules.Files.Contracts/FilesContracts.cs`); `app.file_object` (M003:135-155; storage key starts with `{org_id}/`, `attached_to_type` and `attached_to_id` pair); upload allow-list, magic-byte check, image sanitising and scan pipeline (`Files/FileService.cs`, PDF content check at `FileService.cs:181`, `ImageSanitizer.cs`, `Scanning.cs`); rule data `platform.operational_defaults` for the allow-list; the link-table pattern `work_order_attachment` [V grounding_A section 2.8].
- NOT reusable: `app.document` and `document_revision` (owner kind is asset or asset_class only, M009:8) [V grounding_A finding 11].
- NET-NEW: `part_attachment`, the `hazardous` column, the banner and link on the parts panel. Grounded by search for sds, safety data sheet, hazard: no part-side match [V grounding_A section 1.3].
- Regulation: 29 CFR 1910.1200(g)(8) (sheet readily accessible during the shift) is the cited basis for the lens; this entry makes no compliance claim.

Audit events (registry): `inventory.part.updated` (flag changed, with old and new), `inventory.attachment.added`, `inventory.attachment.removed`. File names are not placed in audit payloads beyond the file id.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: the sheet must be readable at the point of work, before the part is handled, not only after it is issued; so the link is on the line and on the scanned part [V grounding_B row INV-04 failure modes].
- Gwendolyn Hebert [SME]: show the CURRENT sheet only, keep the old ones as history, so nobody follows a superseded revision [V grounding_B].
- Rosalie Thibodeaux [SME]: the banner is one line and one tap on a 320 px screen; a PDF opens in the phone's own viewer [INF].
- A hazardous part with no sheet on file: lean (orchestrator default, to confirm) is to allow the flag and show "No sheet on file" in the banner and on the part list; blocking issue of a hazardous part without a sheet is NOT built [U].
- Role scoping of the document: lean anyone who can see the part can read its sheet [INF]; the sheet carries no cost.

## Acceptance

### INV-04-AC1: Flag a part and attach a sheet (happy path)

- **Given** a part and a user with inventory.edit
- **When** they set Hazardous and upload a PDF sheet of kind SDS
- **Then** the part shows the hazard icon on scr-prt-list and scr-prt-detail, the sheet is current, and `inventory.part.updated` and `inventory.attachment.added` are audited

### INV-04-AC2: Banner and link at the point of work

- **Given** a work order with a line for the hazardous part and a technician with work_orders.execute
- **When** they open the parts panel on scr-wo-parts-panel, including at 320 px
- **Then** the line shows a hazard banner with a link "Safety data sheet" that opens the current sheet, and the sheet opens BEFORE any issue is made

### INV-04-AC3: Viewable from the scan

- **Given** the part's label scanned or its number typed on the phone route (INV-08)
- **When** the part opens
- **Then** the banner and the sheet link show on that screen and the issue step

### INV-04-AC4: Replace keeps history

- **Given** a part with a current sheet
- **When** a newer sheet is uploaded
- **Then** the new one is current, the old one is listed as "Superseded" with its date, and only the current one is linked from the banner

### INV-04-AC5: Hazardous without a sheet (edge)

- **Given** a hazardous part with no sheet
- **When** a line for it is shown
- **Then** the banner reads "Hazardous: no sheet on file", the part list marks it, and issue is still allowed (lean to confirm)

### INV-04-AC6: Upload limits and type refused (negative)

- **Given** a user uploading a sheet
- **When** the file is an executable, over the size limit from rule data, or a type not on the allow-list, or fails the content check
- **Then** the upload is refused with a clear message and no attachment row is created

### INV-04-AC7: Remove an attachment

- **Given** an attachment
- **When** a user with inventory.edit removes it
- **Then** it is no longer linked, `inventory.attachment.removed` is audited, and an earlier audit record of the add remains

### INV-04-AC8: Permission and isolation (negative)

- **Given** a user without inventory.view, and a user of organization B
- **When** the first requests the sheet URL and B requests the A attachment by id or by the file id
- **Then** 403 and 404 respectively with the same body as a missing record, and the storage key of another organization is never served

### INV-04-AC9: Online only

- **Given** the build
- **When** the SDS link is opened with no connection
- **Then** the page shows the standard "can't reach the server" state; no offline copy exists, and the not-walked list says offline sheet access is Run 8

## Out of scope here

Offline cache of sheets (Run 8, 1b); the SAF-08 and SAF-64 pack behaviour; AI document Q and A on sheets (AIF-14); SDS revision tracking beyond current plus history; chemical inventory limits or storage compatibility.

## Open questions

- Should a hazardous part without a sheet block issue: lean no.

## Test notes

unit: current-sheet uniqueness. structural: audit names; migration FORCE RLS; allow-list from rule data (RuleGovernedLiteralTests). integration: upload, replace, refuse type, cross-tenant 404, isolation class for `part_attachment`. E2E: banner on scr-wo-parts-panel at 320 px (`@phone`), sheet opens before issue.

## Closure

Resolved in Run 5 R2 (PARTIAL by design: online only, offline SDS is Run 8): hazardous flag, part attachments (photo, SDS, other) over the file service with one current SDS per part (a new one supersedes), content served with inventory.view (never a public URL), hazard banner with "Open safety data sheet" or "No safety data sheet on file" on the work order Issue dialog, part detail and the scan page. Evidence: R2CatalogueTests, R2PartLineTests, run5-r2 E2E (desktop and 320 px). Disposition: resolved, live-verified.
