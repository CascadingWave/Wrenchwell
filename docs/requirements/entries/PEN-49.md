---
id: PEN-49
title: "Export protection (encrypted export, signed manifest)"
module: "Pack enablement (PEN, Module K)"
priority: Could
phase: run9
slice: "K"
round: "R7"
status: Resolved
source: "Module K PEN-49 (Could, Later); CG-41; F3 CG11; REC-54, 55; counsel question F3 Q6 (open); grounding K6 section PEN-49"
tag: NET-NEW
decisions: ["Addendum D24", "Addendum D30", "Addendum D28", "Addendum D26 (not applicable)"]
owner-overlap: "PLT-31 export service (three manifest writers), PLT-21 encryption in transit and at rest, PLT-03 backups (unchanged), RPT-17 record packet, REC-54 and 55"
screens: []
components: []
---

# PEN-49 - Export protection (encrypted export, signed manifest)

## Requirement

Full source text: "**Export protection.** An export can be encrypted with a key the requester supplies, and the export manifest can be signed. Key custody stays with the requester; backups are not changed (PLT-03)". Priority Could (Later). Source rows CG-41; F3 CG11; REC-54, 55. Open question: counsel F3 Q6 (the signature standard is explicitly unchosen, REC-55).

## Grounding

Tag: NET-NEW. REUSE: the stored ZIP of a completed export and its `manifest.json` (SHA-256 per file), the export permission checks, the audit writer's removal of secret-named properties. NET-NEW: requester-keyed encryption, a signed manifest, a record of what protection was applied.

- Not found by `AesGcm`, `passphrase`, `Rfc2898`, `HMACSHA`, `ECDsa`, `SignHash`, `encrypt` in Exports, Reporting or `scripts/ops`; only unrelated crypto exists (webhook HMAC `WebhookService.cs:60`, TOTP, SAML).
- Manifest today: `ExportService.FinishAsync` (`ExportService.cs:304-345`) writes `manifest.json` with SHA-256 hashes and stores `wrenchwell-export-<id>.zip`; `VerifyHashes` l.380-410 (event `export.hashes_verified`).
- Table `audit.export_manifest` (M005 l.78-98) holds `file_hashes`, `output_file_id`; the record packet writes its own manifest (`RecordPacketService.cs` ~l.279); queued report exports use `app.report_export_request` (M080, M081).
- At-rest encryption of the file store and key ring exists (`KeyRingProtection.cs`); that is platform key custody, not a requester key.

SAF findings for this row:
- SAF-49a: "backups are not changed (PLT-03)" is correct; `scripts/ops/backup.*` has no encryption option.
- SAF-49b: three export paths write a manifest separately (tenant, single record and audit packet in `ExportService.FinishAsync`; record packet in `RecordPacketService`; queued report export in `ReportExportRequestService`). This row states which: protection applies to any stored export ZIP that carries a root `manifest.json` (tenant, single record, audit packet, record packet). Queued report exports (CSV or similar, no ZIP manifest) are not protectable and answer 422.
- SAF-49c: counsel question F3 Q6 is open and the signature standard is unchosen. This row uses a built-in keyed hash (HMAC-SHA-256) as a message authentication code, not a legal e-signature; it makes no claim about legal signature.

## Design

Ruling D24 (Could): built-in .NET `System.Security.Cryptography` only (`AesGcm`, `HMACSHA256`, `Rfc2898DeriveBytes.Pbkdf2`, `HKDF`, `RandomNumberGenerator`); no new library; the key is supplied per request and is never stored or logged. The Developer may defer the whole row with a written reason (register entry K500 onward, D32); if built, this is the design.

- Where the key enters: a job record would persist the request, so a key in the export request would be stored. Therefore protection is applied at download time, not at export creation: new route `POST /api/v1/exports/{id}/protected-file` (permission `records.export`, all sites, as the existing `/exports/{id}/file`; the packet also needs `reports.export` for `record_packet`). Body: exactly one of `key_b64` (32 random bytes, base64) or `passphrase` (at least 16 characters). The body is never echoed, never written to a job record, a log, an audit row or an exception message; the request DTO property names are in the audit writer's secret list; the route carries the `.ReturnsSecret()` marker pattern where it applies to the response stream.
- Envelope (`.wwenc`): header (magic `WWENC1`, KDF id `PBKDF2-SHA256` and iteration count 600000 when a passphrase is used, 16-byte random salt, 8-byte random nonce prefix, frame size 1 MiB), then frames. Each frame is AES-256-GCM with nonce = nonce prefix + 4-byte frame counter, 16-byte tag, associated data = header hash + frame index + final-frame flag, so reordering, truncation and tampering are detected. The ZIP is read from the file store and streamed frame by frame (no whole-file buffer).
- Signed manifest: the manifest signing key is derived from the same key material with HKDF-SHA256 (label `wrenchwell-manifest-v1`, different from the encryption key). The signature is HMAC-SHA-256 over the bytes of the ZIP's `manifest.json`, placed inside the envelope as `manifest.sig` next to the ZIP in an outer container and also returned in the response header `X-Manifest-Signature`. The signature value is NOT stored in the database (a stored MAC over a low-entropy passphrase would allow offline guessing).
- Table `app.export_protection` (new migration, number assigned at build): `org_id, id` (composite PK, UUIDv7), `export_ref_kind` (`export_manifest` or `background_job`), `export_ref_id`, `algorithm` (`AES-256-GCM`), `kdf` (`none` or `PBKDF2-SHA256-600000`), `mac` (`HMAC-SHA-256`), `manifest_sha256` (hash of the manifest signed, public data), `key_source` (`key` or `passphrase`), `frame_count`, `applied_by`, `applied_at`, standard audit columns. No column can hold a key, a fingerprint of a key, a salt-derived value or the signature. FORCE RLS, no DELETE grant. Record type `export_protection` (event `created`, `purge: false`) registered in `system-seed.json`.
- Verification by the requester is offline with the documented procedure (docs only: derive the keys, check the tags, recompute the HMAC); there is no server verify endpoint.
- Audit (same transaction as the row): `export.protection.applied` (export id, algorithm names, key_source, frame count, manifest hash; never key material). Catalog row names the table token `export_protection` so the audit-coverage test finds it.
- Retention and export: the export protection row follows the standard completeness export (automatic, no exclusion). Backups unchanged (PLT-03). RS: export and audit.
- No UI screen: the existing export list gets a "Download protected" action on the same download control (existing list/detail pattern, D27), opened as a small dialog asking for the key.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair (AI lens) [SME]: a key typed into a request body must never reach a log or a job table; storing even a hash of a passphrase invites offline guessing [INF].
- Walter Fontaine (AI lens) [SME]: a licensee that sends a packet to a surveyor wants the recipient to be able to tell the file was not changed; whether that is a legal signature is a counsel question and is not claimed [U].

## Acceptance

### PEN-49-AC1: Round trip with a requester key

- **Given** a completed tenant export (id `0192e4aa-...`) whose ZIP has SHA-256 `9f1c...` and a requester key of 32 bytes `00 01 02 ... 1f` (base64 `AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=`)
- **When** the requester posts that key to `POST /exports/{id}/protected-file` on 2027-02-10
- **Then** the response is a `.wwenc` stream; decrypting it with the same key (a test using only built-in crypto) yields a ZIP whose SHA-256 is `9f1c...`, the `manifest.sig` HMAC verifies over `manifest.json`, and an `app.export_protection` row with `key_source: key` and `frame_count` exists

### PEN-49-AC2: Wrong key, tampering, truncation (negative)

- **Given** a protected download of a 3-frame file
- **When** a test decrypts with a different key, flips one byte in frame 2, or removes the last frame
- **Then** each attempt fails with an authentication error at the first bad frame and returns no plaintext from that frame onward; a file with the last frame removed fails because the final-frame flag is part of the associated data

### PEN-49-AC3: Invalid requests refused (negative)

- **Given** a completed export
- **When** the body has `key_b64` of 31 bytes, or a `passphrase` of 12 characters, or both fields, or the target is a queued report export
- **Then** the answers are `422 protection_key_invalid`, `422 passphrase_too_short`, `422 protection_key_ambiguous` and `422 export_not_protectable` respectively; no `export_protection` row is written and nothing is audited as applied

### PEN-49-AC4: The key is never stored or logged

- **Given** a protected download with passphrase `correct horse battery staple 1943`
- **When** the test scans every text and jsonb column of every `app` and `audit` table, the captured application log and the audit row after the request
- **Then** the passphrase and the key bytes (as text, base64 and hex) appear nowhere; the audit row carries `algorithm`, `key_source` and the manifest hash only; the `GET /exports/{id}` response shows no protection secret

### PEN-49-AC5: Tenant isolation

- **Given** organization A's export id and a valid key
- **When** an organization B administrator, and separately a user of A without `records.export` on all sites, post to the protected route
- **Then** B gets 404 `not_found` and no row or file access occurs; the A user gets the same refusal the existing `/file` route gives; negative control: the A administrator succeeds

### PEN-49-AC6: Audit in the same transaction, and two downloads are independent

- **Given** two simultaneous protected downloads of the same export with the same key
- **When** both complete
- **Then** two `export.protection.applied` rows exist (one per download, written in the same transaction as each `export_protection` row), each file has a different salt and nonce prefix, and both decrypt correctly

## Deferred

D24 allows the Developer to defer this Could row with a written reason in the build-fork register (K500 and up). Counsel question F3 Q6 (signature standard) is not answered by this row. No Run 8 dependency.

## Resolution (Run 9 R7)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aadc4fa (QA, before the code; WIP dc7ccad2); code d9474f6a, 8905482b (M110 and the R7 backend, R6 create routes require an operation id), aef55744 and 09370625 (screens), c783caa8 (D1 signing time, D2 retained records stay readable), 647ef36a and 66e1c9cb (K740: the database clock on every signing path), 56ddef49, 6915e549, 5af52d5b (QA test fixes and the K741 amendments authorized by the Orchestrator), b83fe43e (release notes Module K section), 0d02d59b and ba750b17 (QA E2E spec fixes).
- Suites: unit R7 9 red -> 9/9, full unit 2220/2220; structural Run9RoundR7 59/73 red -> 73/73 (+ slices 143, 76, 153; release notes 6/6); integration R7 91/93 red -> every R7 class green (Run9.R7 93/93 with isolation); regression Export 263/263, Pack|Run9.R2 183/183, Permit|Hold|Run9.R5 330/330, Run9.R6 59/59, Visibility|Run9.R4 146/146, Audit 442/442, Isolation 1568/1568; signing classes after K740/K741: R2RetentionAnchor 13/13, R3SignatureContent 16/16, R3StepUp 14/14, R3GroupAck 7/7, R3SlotView 4/4, R3Amendment 5/5, R3Certification 7/7, Run3 Signature|Closeout|Seal 115/115; frontend R7 7 red -> 7/7, full 2028/2028; ng build initial 599.00 kB of 600 kB; E2E run9-r7 first pass 1/3 (spec route and selector defects, one screen fix), then 3/3 three times; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r6 + assets-r4 + locations-r4 23/24 then the run9-r6 timing race fixed in the spec (a0379d59) and run9-r6 3/3 three times; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Platform, export protection, release evidence, clock health and pack switch-off are RS for Scott (Gate 5: K717-K742). Deferred UI recorded in finding R9-F22. The orchestrator closes after merge.
- This entry: no protected-download screen (R9-F22); the server route and the file format are built and tested.
