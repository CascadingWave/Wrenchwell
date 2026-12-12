---
id: WRQ-03
title: "Request fields, photos and malware scan"
module: "Work requests (WRQ)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R2 (tests 93964c5, 452e1b2; code def71ab, 0478726, 97340f5; R2 close commit after 97340f5); integration Run3 529/529 and E2E run3-r2a, run3-r2b green on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WRQ-03; docs/requirements/modules/cmms-business-requirements.md line 29; PR03 6.1"
parent: "WRQ-03 (Module A). Tags CMP 4/4; RES 3; SME:RT."
decisions: ["Addendum D5", "Addendum D6", "BR D3", "R-6"]
owner-overlap: "WRQ-04 location/asset picker, WRQ-11 request custom fields, Files module limits, MOB-25 compression and retry"
screens: ["scr-wrq-public-form", "scr-wrq-staff-add", "scr-wrq-detail"]
components: []
---

# WRQ-03 - Request fields, photos and malware scan

## Requirement

Full source text: "A request captures: description, location or asset, requester identity and contact, requester-suggested urgency, multiple photos, and admin-defined custom fields. Photo and file uploads have admin-set type and size limits and are scanned for malware before they are stored."

Screens: scr-wrq-public-form and scr-wrq-staff-add (same form on both routes), scr-wrq-detail. Permission area: requests (create).

NET-NEW: request fields and `request_attachment`. REUSE: `Wrenchwell.Modules.Files` FileService (25 MiB cap rule `file.max_bytes`, allowed types PDF/PNG/JPEG/CSV/TXT, sanitised name, extension match, magic-byte check, per-organization quota) [V grounding_A section 6]. Gap: there is no malware scanner hook (`scan_status` stays `not_scanned`, as-built M14), no HEIC/WebP support, no image library, and no anonymous upload route.

Decision (RS, security and files): add an `IMalwareScanner` hook. The default implementation holds anonymous uploads as `pending_scan`, not viewable or downloadable by staff until a scanner marks them clean; anonymous uploads are allow-listed to JPEG and PNG, EXIF location is stripped on store, and per-attachment and per-request size caps apply. If no scanner is wired, anonymous attachments stay unavailable (fail closed) and the form says photos can be given to the person who answers; this is listed under Security findings carried. Staff attachments use the existing service with the documented limit (scan_status unchanged, HEIC refused with guidance). Urgency is saved as a suggestion only; the planner sets the real priority. Audit: requests.attachment.added.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: a polyglot or ZIP bomb through the public form; an unimplemented scan hook must fail closed, not skip [V grounding_B2].
- Rosalie Thibodeaux [SME]: an 8 MB phone photo on a 3G link; compression before upload matters more than the limit (MOB-25) [V].
- Phone photos are often HEIC, which the file service refuses today; the message must say what to do [V grounding_A].
- Whether a real scanner is purchased is [U]; no spend assumed.

## Acceptance

### WRQ-03-AC1: Three photos and suggested urgency

- **Given** the request form
- **When** a requester attaches three JPEGs within limits and picks urgency High
- **Then** all three are stored linked to the request, urgency is saved as a suggestion only, and the priority stays unset for the planner

### WRQ-03-AC2: Disallowed content refused (negative)

- **Given** an executable renamed .jpg, an HTML file renamed .jpg, and a file over the size limit
- **When** each is attached
- **Then** the first two are refused by content check (not file name), the third states the limit, nothing is stored, and the typed text is kept

### WRQ-03-AC3: Unscanned anonymous upload is held

- **Given** an anonymous submission with one JPEG and no scanner wired
- **When** a staff user opens the request
- **Then** the attachment shows "pending scan", cannot be viewed or downloaded, and no download is audited as served

### WRQ-03-AC4: Quota and tenant isolation

- **Given** an organization at storage quota, and a user of organization B
- **When** an upload is attempted and B requests an A attachment id
- **Then** the upload is refused with the quota message, and B gets 404

### WRQ-03-AC5: Phone upload on a slow link

- **Given** a 320 px phone on a slow link
- **When** the requester picks a camera photo
- **Then** it is compressed before upload with progress shown, a failure says plainly it did not attach with a Retry, and no sideways scroll occurs

## Out of scope here

A real malware scanner (not purchased; documented limit); request custom field definitions (WRQ-11).

## Open questions

- Whether to disable anonymous attachments entirely until a scanner exists (alternative in R-6); this entry builds the hold and fail-closed behaviour.

## Test notes

backend: scanner hook default, EXIF strip. api: refusal messages, pending-scan download denial. e2e: three-photo submit, @phone.
