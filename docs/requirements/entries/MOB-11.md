---
id: MOB-11
title: "Camera: several photos, compression, simple markup and background upload that never blocks closing"
module: "Mobile and offline (MOB) - device features"
priority: Must
phase: run8
slice: "WS-D"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 31 (MOB-11); Addendum 2.3, D7, D29, G10, M11; grounding section 5 (attachments REUSE, FileService rules), section 2 (client_file_id); Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-11 (Module E). 1a: browser capture. Background upload after the screen closes is 1b."
decisions: ["Addendum D7", "Addendum D29", "Addendum G10", "R8-35"]
owner-overlap: "MR8-10 (clientFileId), MOB-24-R8, MOB-06 (storage), MOB-07"
screens: ["scr-mob-camera", "scr-mob-markup"]
components: ["expo-camera capture", "expo-image-manipulator", "encrypted file store", "upload queue"]
---

# MOB-11 - Camera: several photos, compression, simple markup and background upload that never blocks closing

## Requirement

Full source text (MOB-11, cmms-business-requirements-E-mobile-and-offline.md line 31): "Camera: several photos per record, simple markup, compression on the device, background upload with progress and retry; an upload never blocks closing a work order. **1a behavior:** photo capture or file pick in the browser, compression before upload where the browser allows, upload with progress and retry while the page is open; background upload after the screen closes is 1b"

REUSE: attachment and step-photo multipart routes with file type allow-list and scan hold (`FileService`), and the `client_file_id` column wired by MR8-10 so a retried upload is recognised. NET-NEW: up to 10 photos per record; compression to a long edge of 1600 px, JPEG quality 0.7, target at most 1.5 MB, the original kept until the upload is confirmed; simple markup (freehand pen, arrow, text label up to 80 characters, 3 high-contrast colours, undo) flattened to JPEG; files encrypted per file at rest (D7); upload runs in the background with progress and retry, at most 2 at a time, depends only on its parent record op, and NEVER blocks closing a work order. Server quota 500 MB per device per day (D29): beyond it the upload waits for the next day with the message "Photo upload paused: daily limit". Ruling R8-35: those numbers are conservative defaults to confirm with a practitioner.

Screens: scr-mob-camera, scr-mob-markup. Round R3, workstream D.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Rosalie Thibodeaux [SME]: take five photos, mark the cracked fitting, close the job, and let the photos catch up later.
- Priya Nair [SME]: photos hold site detail; encrypted on the device and in app-private storage only.

## Acceptance

### MOB-11-AC1: Compression and limits

- **Given** a 4032x3024 photo of 6.2 MB and an 11th photo on one record
- **When** each is added
- **Then** the stored file is at most 1600 px on the long edge and 1.5 MB, and the 11th is refused with "Up to 10 photos per record"

### MOB-11-AC2: Upload never blocks close

- **Given** 3 photos still uploading and the technician closes the work order
- **When** the closeout is sent
- **Then** the closeout applies; photos upload after and retry with progress until confirmed, and the originals stay until then

### MOB-11-AC3: Retry recognised

- **Given** a photo upload whose response was lost
- **When** the same client file id is uploaded again
- **Then** the server recognises it (no second file) and the app marks it uploaded

### MOB-11-AC4: Markup and encryption

- **Given** a marked-up photo with an arrow and the label "Crack here"
- **When** the file bytes are searched at rest
- **Then** the saved image has the markup flattened in and no plaintext EXIF location is stored

### MOB-11-AC5: Quota (negative)

- **Given** a device that has uploaded 500 MB today
- **When** another photo is queued
- **Then** the upload waits for the next day, the queue keeps it, and the user sees "Photo upload paused: daily limit"

## Out of scope here

Video and documents capture. Voice (MOB-13 deferred).

## Test notes

R3b note (Developer): modules (compressionPlan/canAddPhoto/quotaState, uploadQueue, markup) + the camera jest layer (addPhotoAsync) are built and green (photos.test, uploadQueue.test, camera-markup.test). OWED at Gate 5 device validation: the native camera capture surface and the EXIF-stripped-at-rest proof (device-tier, not a code gap). AC5 quota is client-side accounting (K8-35); server enforcement rides R4.

unit (mobile): compression params, upload queue. integration: clientFileId replay (REUSE+). owed device check: camera capture.

## Resolution (Run 8 R3, recorded 2026-11-13)

- **Built:** Camera module: up to 10 photos per record, compression plan (1600 px / 0.7 / 1.5 MB, never upscaled), upload queue (2 in flight, same clientFileId retry with backoff, originals kept until confirmed, never blocks a closeout), simple markup (pen, arrow, label up to 80, 3 colours, undo, flatten).
- **Evidence:** Commits fc874c3 (R3a modules), 779a03b (R3b screens), 8072a7f (R3 review fix: op bodies on the real server contracts; backend `Run8/R3ContractTests.cs` 18/18 against the real API, dev_status R4 close). Tests: `mobile/src/media/__tests__/photos.test.ts`, `uploadQueue.test.ts`, `mobile/src/screens-tests/camera-markup.test.tsx`.
- **Amended or owed by ruling:** K8-35: the daily quota is client-side accounting (server enforcement rides R4). Owed real-device checks: the native camera capture surface and EXIF stripped at rest.
- **Disposition:** Resolved - built red-first and verified by the automated suites (mobile Jest/RNTL, backend integration against the real API); NOT yet live-verified: the Gate-4 runtime validation on the live stack and the live Playwright phone runs (e2e-mobile, port 8082) are owed.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Resolution (Run 8 wiring round, 2026-11-13)

- **Built:** W3a/W3b (K8-91, K8-93, K8-95): real Photos screen from the work order (?recordId= fixed), "From library" (expo-image-picker) and "Take photo" (expo-camera CameraView); compression to 1600 px long edge / JPEG 0.7 stepping down only over 1.5 MB; photo bytes AES-GCM sealed under the partition key (D7); persistent upload rows with UUIDv7 clientFileId, resume after restart and after every pass; 10 per record; Upload queue with Retry; Mark up (Pen/Arrow/Text/Undo) flattened into the pixels; daily quota "Photo upload paused: daily limit" (local day, nothing discarded); uploaded photos evictable (K8-104, K8-106).
- **Evidence:**
  - AC1 PROVEN-LIVE: e2e-mobile/w3-photos.spec.ts W3-1 (the 4032x3024 photo is stored at 1600 px long edge and <= 1.5 MB) and W3-3 ("Up to 10 photos per record", the 11th refused) - dev_scratch/w3dev/w3-photos_run2.log, w3-photos_run3.log, w5bdev/regress-w3w4a.log.
  - AC2 PROVEN-LIVE: w3-photos.spec.ts W3-2 (two photos waiting offline, the closeout applies on the server with 0 photos while uploads fail, then "Retry" on the Upload queue sends both, "2 uploaded") - same logs. The progress shown is the waiting/uploaded chip; no upload percentage (disclosed K8-93).
  - AC3 PROVEN-LIVE: W3-1 (each POST carries a UUIDv7 clientFileId; a repeat is answered 200 Idempotent-Replayed with the same attachment; the phone shows "2 uploaded") - same logs.
  - AC4 PROVEN-LIVE (flatten) + DEVICE-OWED (at rest): W3-4 (arrow, pen and "Crack here" burned into the stored pixels, > 200 red pixels) - same logs; w3-photos-camera.spec.ts W3-5 fake-camera capture (w3dev/w3-camera_run1.log, run2.log).
  - AC5 PROVEN-JEST: w3b-quota-request.test.tsx Q1/Q2 (w5cdev/jest_full.log, 126/126 suites); a browser cannot reach the limit - the server bounds upload_quota_mb_per_day to 50-4096 MB and the daily count is device-side (K8-94 (2)).
  - Register: K8-91, K8-93, K8-94, K8-95, K8-104, K8-106.
- **Owed (device checks):** native camera capture; no plaintext EXIF location and AES-GCM ciphertext for photo files at rest on a phone; picker cache copy deleted; view-shot flatten pixel semantics on native (K8-93).
- **Disposition:** Resolved - proven live through the real screens; device checks owed: native camera capture, EXIF/encryption at rest on a phone, picker cache cleanup, native view-shot flatten.
