---
id: WOM-23
title: "Photos, PDFs and files attached to a work order, with before/after label"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3 s2_rows.md WOM-23; cmms-business-requirements.md line 80; Architecture Addendum v1 D6; round R5"
parent: "Row: 'Multiple photos, PDFs and other files can be attached from camera or gallery, including offline, with an optional before/after label.' Phase: 1a online only; offline queue is 1b (PR03 1.1)."
decisions: ["D6", "Q10", "PR03 1.1", "A12"]
owner-overlap: "WOM-23 owns attachments on a work order; the file service owns storage, quota and content checks; WOM-57 owns files in comments; WOM-30 owns attachments after close (addendum)"
screens: ["scr-wom-execute", "scr-wom-detail"]
components: []
---

# WOM-23 - Attachments on a work order

## Requirement

Source row text (grounding_B1.md, WOM-23): "Multiple photos, PDFs and other files can be attached from camera or gallery, including offline, with an optional before/after label. Phase: 1a attaches from camera or gallery while online; queueing attachments while offline is 1b (PR03 1.1)." Priority Must, phase 1a, evidence CMP 3/4; RES 3; SME:RT; PR03 1.1; open-question cell: size and retention limits.

Scope in Run 3: online only (decision A12); no offline queue. Staff uploads use the existing file service (Addendum D6): types PDF, PNG, JPEG, CSV, text, 25 MiB each, magic-byte check, tenant storage quota. HEIC and WebP are refused with guidance (the file service has no such support). `scan_status` stays `not_scanned` and the screen says so (same documented limit as C-03).

Reuse status: REUSE `Modules.Files/FileService.cs` (`StoreUploadAsync`, `app.file_object` with AttachedToType/AttachedToId, `ClientFileId` unique per organization), the multipart pattern of `Api/Endpoints/QualificationEvidenceEndpoints.cs:37-84`, limits in `system-seed.json:128-129`. NET-NEW: `work_order_attachment` link (or file_object attached type work_order) with before/after label, and a photo capture input (grounding_A section 6: found by `capture=`: nothing, so the camera input is NET-NEW; the existing `features/labels/scanner.ts` camera is for scanning only).

Screens: attach control on scr-wom-execute (phone first) and attachment list on scr-wom-detail. Permission area: work_orders (create to add, view to open); download follows the order's permission and site scope.

Decision: a file attached to a Closed order is recorded as an addendum (WOM-30), not an edit; the original attachments stay. Decision: capture time and location metadata of a staff photo are not stripped silently; the screen says metadata is kept (D5 strips EXIF only for anonymous uploads).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: a nameplate photo is the proof; in a dead zone the upload fails and the UI must say plainly it did not attach [V grounding_B1 WOM-23].
- Walter Fontaine [SME]: do not strip capture time or location metadata silently [V grounding_B1].
- Priya Nair [SME]: the file service limits and magic-byte check apply; no antivirus in this release, said on the screen [V grounding_A section 6].
- Anil Raman [INF]: a before/after label links a photo to the failure it shows; label is optional.
- HEIC from iPhones is a likely first failure [INF]; the refusal text must explain how to send JPEG.

## Acceptance

### WOM-23-AC1: Three photos with labels

- **Given** a technician on scr-wom-execute with an In progress order
- **When** they pick three JPEG photos from the gallery and label one 'before' and one 'after'
- **Then** all three attach, each shows its label, and one audit event workorders.attachment.added is written per file

### WOM-23-AC2: File refused by the service (negative)

- **Given** a 26 MiB PDF, an executable renamed .jpg, a HEIC photo, and a tenant at storage quota
- **When** each is attached
- **Then** each is refused with its own specific message (size limit stated, content mismatch, HEIC guidance, quota) and nothing is stored or linked

### WOM-23-AC3: Closed order becomes an addendum

- **Given** a Closed work order
- **When** a permitted user adds a photo
- **Then** it is recorded as a dated addendum with a reason, the earlier attachments are unchanged, and the order row is not edited

### WOM-23-AC4: Who can open the file

- **Given** a stored attachment
- **When** a technician on the order, a user without work_orders.view, and a user of organization B request it
- **Then** the first receives it with safe download headers, the second gets 403, organization B gets 404 with no hint, and each download is audited

### WOM-23-AC5: Phone on a slow link (SME edge)

- **Given** a technician on a 320 px screen in a weak-signal spot
- **When** the upload fails
- **Then** the thumbnail row shows 'Did not attach' with Retry, no success state appears, the retry uses the same client file id so only one file exists, and the page does not scroll sideways

## Out of scope here

Offline queueing (1b, Run 8), thumbnails and image processing (none in the stack), antivirus scan, video, retention limits beyond the existing file record type.

## Open questions

- Size and retention limits per attachment (source open question); Run 3 uses the file service default.

## Test notes

backend: file service reuse, closed-order addendum. api: 403/404, refusal messages. e2e (@phone): gallery pick, failure and retry.
