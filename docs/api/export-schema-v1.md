# Export schema v1 (single-record export, audit packet, record packet)

Run 15 R3 (REC-36, REC-37; Functional Spec Pack D R3 section 4.5). This document describes the files inside an
unprotected export zip and their keys. The code of record is
`backend/src/Wrenchwell.Modules.Exports/ExportService.cs`; a structural test (`Run15RoundR3Tests.REC36_Schema_*`) pins
the key names below. Times are UTC ISO 8601; ids are UUID v7 strings; hashes are lowercase hex SHA-256.

Exports created after Run 15 R3 carry manifest `schema_version` **"1.1"** (adds `verify.json`, `signatures.csv` and
the completeness keys `counts`, `partial`, `excluded_reasons`). Exports created before keep `"1.0"` and lack those keys.

## Files in the zip

| File | When | Content |
|---|---|---|
| `manifest.json` | always | who, when, scope, schema version, the SHA-256 of every other file, completeness (below) |
| `record.json` | single record, electronic format | the exported record's row |
| `related.json` | single pack record, when it has followers | the follower rows of the record, keyed by table |
| `verify.json` | single pack record and inspection set (1.1) | one row per signature: the verify result |
| `signatures.csv` | single pack record and inspection set (1.1) | the same rows as `verify.json`, as CSV |
| `audit-trail.json` | single record | the audit rows of the record and of its followers and attached documents |
| `retention.json` | always | retention status and legal holds of the exported records |
| `documents.json` | single asset | the asset's documents and revisions |
| `files-withheld.json` | when files were left out | files waiting for, or failing, the safety scan (ids and stored names only; bytes never shipped) |
| `readable.html` | readable format | the printable view (Signatures table and "As signed" section for a pack record) |

## `record.json`

The row of the exported record's table, every column by its database name (`row_to_json`), with secret columns
(`password_verifier`, `previous_verifiers`, `token_hash`, `access_token_hash`, `secret_enc`, `code_verifier`,
`mail_secret_enc`, `pin_verifier`, `key_hash`, `response_body`, and any `*_enc`, `*_verifier`, `*_verifiers` column)
replaced by `"[redacted]"` and `search_vector` removed. Fields hidden from the exporter are masked.

Entity types and tables: `app_user` (app.app_user), `role` (app.role), `site` (app.site), `legal_hold`
(rules.legal_hold), `purge_policy` (rules.purge_policy), `location_node` (app.location_node), `asset` (app.asset),
`pack_record` (app.pack_record). The columns of each table are listed in `docs/data-dictionary/`.

Keys of a `pack_record` export: `org_id`, `id`, `record_type_id`, `site_id`, `asset_id`, `location_node_id`, `title`,
`status`, `fields` (object; the record form's values), `record_version`, `closed_at`, `closed_by`, `sealed_regulated`,
`created_at`, `created_by`, `updated_at`, `updated_by`, `row_version`, `layout_version`, `locked_at`,
`locked_by_signature_id`, `occurred_at`, `late_entry`, `late_reason`, `offline_unverified`, `client_hold_as_of`,
`source_ref`.

## `related.json`

An object whose keys are the follower tables of the record type in the retention catalog (`rules.record_type`
`follows`), each holding an array of rows (all columns, secrets redacted as in `record.json`). A table with no rows is
left out. For a pack record the keys are:

- `app.record_signature`: `org_id`, `id`, `pack_record_id`, `record_version`, `signer_user_id`, `signer_name_printed`,
  `meaning`, `signed_at`, `level`, `auth_method`, `record_hash`, `hash_alg`, `signed_content`, `actor_kind`,
  `session_id`, `slot_no`, `created_at`, `created_by`, `updated_at`, `updated_by`, `row_version`, `subject_kind`,
  `certification_id`, `slot_rule_id`, `slot_group`, `override_reason`, `captured_offline`, `client_time`, `device_id`,
  `work_order_permit_id`, `document_revision_id`, `entry_id`, `content_version_id`, `meaning_label`.
- `app.pack_record_addendum`: the dated corrections of the record (columns in `docs/data-dictionary/app.md`).
- `app.pack_record_entry`: the entries of the record (columns in `docs/data-dictionary/app.md`).
- `app.pack_record_link`: the links of the record; a link whose target the exporter cannot see is dropped.

## `verify.json`

An array, one object per signature of the exported record(s):

| Key | Type | Meaning |
|---|---|---|
| `signature_id` | uuid | the signature row id |
| `signer_user_id` | uuid | the signer |
| `signer_name_printed` | text | the printed-name snapshot taken at signing |
| `meaning` | text | the signature meaning code (for example `review`, `approval`) |
| `signed_at` | timestamp | server time of signing (UTC) |
| `level` | text | `simple` or `part11` |
| `hash_alg` | text | the hash identifier stored with the signature (today `sha256-jcs`) |
| `record_version` | integer | the record version that was signed |
| `stored_hash_ok` | boolean | the stored signed content still hashes to the stored hash |
| `live_result` | text | the result of comparing the signature with the record as it is now (values below) |

`live_result` values:

- `verified`: the stored content matches its hash and the record is unchanged since signing (or locked at the signed version).
- `changed_after_signing`: the record changed after this signature (a later version exists).
- `stored_content_altered`: the stored signed content no longer matches its stored hash.
- `content_not_stored`: the signature has no stored content to compare (older signatures).
- `algorithm_unsupported`: the stored `hash_alg` is not known to this release (never reported as a mismatch, never re-hashed).

## `signatures.csv`

UTF-8, comma separated, RFC 4180 quoting, one header line, the same rows as `verify.json`. Columns in this order:
`signature_id`, `signer_user_id`, `signer_name_printed`, `meaning`, `signed_at`, `level`, `hash_alg`,
`record_version`, `stored_hash_ok`, `live_result`.

## `manifest.json`

| Key | Meaning |
|---|---|
| `manifest_id`, `organization_id`, `kind`, `scope` | the export and what it covers (`scope` is `{ entity_type, entity_id }`, `{ from, to }` or `{ whole_organization }`) |
| `requested_by`, `requested_at`, `completed_at` | who asked and when |
| `schema_version` | `"1.1"` for exports created after Run 15 R3 (`"1.0"` before) |
| `row_count` | rows exported |
| `files` | object: file name -> SHA-256 of that file's bytes (every file in the zip except `manifest.json`) |
| `audit_chain` | `{ result, verification_id, break_seq, detail }` of the chain check at export time |
| `formats` | `readable`, `electronic` |
| `files_withheld` | number of files left out (listed in `files-withheld.json`) |
| `audit_trail_masked_rows`, `audit_trail_note` | trail rows whose values were masked for the requester (they no longer match the stored row hash) |
| `counts` | `{ records_included, records_excluded, signatures_included }` (1.1) |
| `partial` | boolean: true when anything was excluded (1.1) |
| `excluded_reasons` | array of codes (1.1), never an id or a name |

`excluded_reasons` codes: `no_export_permission_at_site`, `record_type_hidden`, `record_unreadable`,
`files_withheld`, `trail_rows_masked`. A set never lists a record the requester cannot read; the excluded count and
the reason codes are always present, so a silent drop is visible. A single record the requester cannot read is a 404
and produces no export.

## Checking an export

- Online: `POST /api/v1/packets/{id}/verify` (records.export) re-hashes a stored packet against its stored hash and
  every entry against `manifest.files`; `POST /api/v1/exports/{id}/verify` (records.export) does the same for an export.
- Offline: see `docs/runbooks/inspection-copy-verify.md`.
