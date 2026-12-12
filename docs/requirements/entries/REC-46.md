---
id: REC-46
title: "Documentation controls"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R3"
status: Resolved
source: "F3 file row REC-46; grounding G3 (REC-46); Addendum PD1, PD20"
tag: PARTIAL
decisions: ["PD1", "PD20", "R12 of G3", "RC3 (controlled document types, not document_kinds)"]
owner-overlap: "REC-43 (the validation package is registered as a restricted document), REC-58 (R9, signed controlled documents)"
screens: ["documents/controlled", "documents/:id"]
components: ["pack config_lists (controlled document type values)", "pack_settings regulated_records.restricted_document_types and restricted_document_roles (protected)", "DocumentService.LoadAsync register branch and VisibleDocumentsAsync", "DocumentService.DownloadAsync audit row", "event assets.documentrevision.downloaded"]
---

# REC-46 - Documentation controls

## Requirement

**Documentation controls.** System documentation (administrator guide, security pack, data dictionary, validation package) has revisions with dates and authors. Access follows roles: administrators and auditors see all; others see user guides. Revisions are kept; distribution of controlled copies is logged. Acceptance (F3): an older revision is still readable and marked superseded; an unpermitted user cannot open the validation package. Priority: Should (Pack-1). Source: 21 CFR 11.10(k)(1), (2); PLT-07; PLT-40.

## Grounding

Tag: PARTIAL. Source: G3 REC-46, re-verified on main 6bc2978c, with a correction.

- Revisions are immutable and superseded, approval is second-person, old revisions stay readable (`Modules.Assets/Documents.cs:18-20`, `ControlledDocuments.cs:23-60`); `DownloadAsync` serves bytes with no audit row (`Documents.cs:217-231`).
- **Correction to G3:** pack `document_kinds` are procedure kinds (a document with a `document_kind_code` takes only the procedure routes, 409 otherwise, `Documents.cs:385`), and `app.visibility_rule.subject_kind` is CHECK-limited to `record_type` and `field` (`M097_PeopleAccessPackFlags.sql:90,107-109`), so neither G3 route fits. Controlled register documents are typed by the config list "controlled document type"; their one load choke point is `DocumentService.LoadAsync` (register branch, `Documents.cs:746-767`).

## Design

- Pack `config_lists` adds the types `user_guide`, `admin_guide`, `security_pack`, `data_dictionary`, `validation_package`. Two protected pack settings (changed by draft plus second-administrator approval): `restricted_document_types` (default the last four) and `restricted_document_roles` (default `Administrator`, `Read-only/Auditor`).
- With the pack on, a register document of a restricted type is refused (unknown-id 404, absent from lists and pickers, no existence oracle) to a caller holding none of the roles. Revisions keep dates and authors; older revisions stay readable and labelled superseded.
- `DownloadAsync` writes one `assets.documentrevision.downloaded` row (document, revision, type code, user) for every register document before the bytes are returned, in the request's unit, so a failed audit serves nothing. Asset documents write no new row. Nothing is purged.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Security lens (Priya Nair persona): the security pack and the validation package describe the product's controls, so they are for administrators and auditors only [SME]. Records lens (Walter Fontaine persona): "distribution of controlled copies" means each download is an event, not each view [SME].

## Acceptance

### REC-46-AC1: an unpermitted user cannot open the validation package
- **Given** Alpha (synthetic) with the pack on, a register document "Validation package 0.2.0" of type `validation_package`, Rosalie Vance (technician) and Priya Raman (administrator)
- **When** Rosalie opens it, lists documents, and Priya opens it
- **Then** Rosalie gets 404 on the id and the document is absent from her list and pickers; Priya opens it; a `user_guide` document is readable by Rosalie

### REC-46-AC2: an older revision is readable and superseded; each download is logged before bytes
- **Given** the package with revisions 1 and 2, and Hana Ito an auditor
- **When** Hana downloads revision 1 and revision 2, then a forced audit-write failure occurs on a third download
- **Then** revision 1 is labelled superseded and downloads, each download wrote one `assets.documentrevision.downloaded` row with document, revision, type code and user, and the failed audit served no bytes

### REC-46-AC3: isolation and the protected setting
- **Given** Nadia Cole (administrator of organization Bravo) and an administrator drafting a change to `restricted_document_roles` in Alpha
- **When** Nadia asks for Alpha's document id, and the drafter approves their own setting change
- **Then** Nadia gets 404 and no row is written; the self-approval is refused, and with the pack off no new restriction or download row applies

## Resolution (Run 15 R3)
Resolved in the Run 15 R3 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R3 STOP IDLE); evidence: tests REC46_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
