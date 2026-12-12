---
id: REC-52
title: "No external signers on Part 11 style slots; outside signatures attach as labelled scans"
module: "Pack D Regulated electronic records (REC)"
priority: Should
phase: run15
slice: "F3"
round: "R4"
status: Resolved
source: "F3 file row REC-52; grounding G3 (REC-52, ruling R5); Addendum PD14, PD10"
tag: PARTIAL
decisions: ["PD14", "PD10", "RD4", "PEN-25", "D3", "D10", "RC4 (scan is a linked document)"]
owner-overlap: "REC-35 (access review lists external signers, R3), REC-57 (signers report), REC-03 (per-type level, R1)"
screens: ["pack-records/:id (attach outside scan)", "admin/external-accounts", "admin/pack-settings"]
components: ["ExternalSignerRule (RecordSigning.SignCoreAsync, AssignAsync, external account creation)", "pack setting allow_external_signers_part11", "PackOutsideSignatureLabel (record view, print, single export, packet)", "link kind document with role outside_signature_scan", "route metadata scan"]
---

# REC-52 - No external signers

## Requirement

Requesters using a link or QR code (D3), contractors and visitors cannot sign Part 11 style records. A contractor's paper or outside signature may be attached as a scan, shown as an attachment and labeled "not an electronic signature under this pack". Acceptance (F3): an external session cannot reach a signing slot; an attached scan shows the label. Priority: Should (Pack-1). Source: S11 11.200(a)(2); D3; PLT-53; SME:WF, PN. Open question Q16 (contractor accounts or paper) stays recorded.

## Grounding

Tag: PARTIAL, with the conflict between RD4 and the built sign-only accounts. Re-read on main 6bc2978c.

- Public intake has no session and no sign permission (Public routes carry `.Public()`; `STR/EndpointMetadataTests.cs`). External read accounts are refused a slot (`ExternalReadNoSlot`, `Retention/RecordSigning.cs:702-712`). A record-level sign route refuses any external account (`PackRecordService.cs` `SignVisibleAsync`).
- Sign-only accounts (PEN-25) sign one assigned type and slot with the full ceremony and expire (`Retention/RecordSigning.cs:288-300,588-594`; `Data/HandWritten/Run9R3.cs:248-249`): they can satisfy the mechanics but RD4 says no external signers.
- G3 premise corrected: there is no stored scan on a pack record (no file column in the pack record tables); Fleet's `outside_copy` is a boolean field (`Packs.Content/fleet/fleet.pack.json:1826-1832`). A record can link a register document (link kinds `document`, `document_revision`, free role code) and a layout can allow chosen link kinds after the lock (`Retention/PackRecordLinksEntries.cs:49-62,147`).

## Design

- Ruling (PD14, RS): sign-only accounts stay for `simple` slots; on `part11` slots they are refused unless the protected setting `allow_external_signers_part11` (default false, second administrator) is on. One helper refuses at signing (403 `external_signer_part11_refused`, audited `records.signature.refused`), at slot assignment (422) and at account creation (422); gated by the pack switch.
- Outside scan: a register document linked to the record with link kind `document`, role `outside_signature_scan`, allowed after the lock through the layout's `post_lock_link_kinds`. Wherever it is shown (record view, print, single-record readable copy, packet) it carries the label from the layout string `outside_signature_label` (default "Attached scan of a signature made outside this system. Not an electronic signature under this pack."), as an attachment, never in the signature table and never counted as a signature.
- A structural scan pins that no public route has a signing path segment. Sign-only accounts are listed in the signers report and, by R3, in the access review.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Workflow lens (WF): a contractor signing on paper at the dock is common; the scan path must be one step, not a failure [SME]. Counsel lens (PN): whether a contractor account may ever give a Part 11 signature is counsel's call (Q16); the setting stays off by default.

## Acceptance

### REC-52-AC1: a sign-only account is refused on a part11 slot and allowed on a simple slot
- **Given** Lakeview Plant (Alpha), a sign-only account for contractor Sam Reyes scoped to record type "Calibration visit" slot 2, the type at level `part11`, the setting off
- **When** Sam signs slot 2, then an administrator tries to assign Sam to that slot on a second record, then Sam's scope points at a `simple` type and he signs
- **Then** the signing is refused 403 `external_signer_part11_refused` with one `records.signature.refused` row and nothing stored; the assignment is refused 422 with the same code; the `simple` signing succeeds with the full ceremony; with the protected setting approved by a second administrator the `part11` signing succeeds (password plus second factor)

### REC-52-AC2: external sessions reach no signing route (negative control)
- **Given** an `external_read` account, a QR intake session of a public requester and a signed-in Alpha person without the sign verb
- **When** each calls the slot sign route, the record sign route and the slot assignment route, and the route metadata scan runs over the host
- **Then** every call is refused (403 or 404), nothing is stored, and no route with `PublicEndpoint` metadata has a `sign`, `signatures` or `slots` path segment (with a planted-route detector control)

### REC-52-AC3: an attached scan shows the label; cross-org control
- **Given** a locked record of a Pack D type, a scanned contractor sheet stored as register document "Outside sign-off 0615", and Nadia Cole (Bravo administrator)
- **When** Dana Ortiz links the document with role `outside_signature_scan` after the lock, opens the record, its printable page, the single-record readable copy and the packet, and Nadia tries to link the same document to an Alpha record
- **Then** the link is stored once (a second identical link is 409 `link_exists`), the label shows beside the attachment in all four outputs, the signature table and signature count are unchanged, and Nadia gets the unknown 404

## Resolution (Run 15 R4)
Resolved in the Run 15 R4 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R4 STOP IDLE); evidence: tests REC52_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
