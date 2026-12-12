---
id: SAF-17
title: "One procedure, many assets; the no-procedure list"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-17 (F1-B); CG-G16; grounding G2 (SAF-17)"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S6", "Run 12 Addendum S7", "Run 12 Addendum S27", "PEN-35", "PEN-39", "AM-14"]
owner-overlap: "AST-12 pack flags (Closed, AM-14), PEN-35 (document links), PEN-39 (protected flag guard), SAF-18 (exception), SAF-35 (asset flag requirement), SAF-70 (R6 dashboard tile), SAF-69 (R6 packet)"
screens: ["No-procedure list", "Procedure detail (links panel)"]
components: []
---

# SAF-17 - One procedure, many assets; the no-procedure list

## Requirement

**One procedure, many assets.** A procedure can cover many assets (a common procedure); each covered asset is linked, and a link records type and location. An asset with the "lockout required" flag (AST-12) and no linked procedure and no recorded exception (SAF-18) shows status "no procedure" on the asset, on the safety dashboard (SAF-70) and in the audit packet. **Acceptance:** Given an asset flagged lockout required, when no procedure or exception is linked, then it appears in the "no procedure" list.

Priority (F1 file): Must (Pack-1)

Source (F1 file): REG [V] 1910.147(c)(4)(i); OSHA directive documentation paragraph (common procedure identifies equipment by type and location); CORE AST-12

Open question (F1 file): none

## Grounding

Tag: PARTIAL. REUSE: `app.document_link` (many to many), the asset pack flag and the asset list filter. NET-NEW: link type and location columns, the "no procedure" query, flag definitions from the manifest.

- Links: `app.document_link (document_id, target_kind IN ('asset','location_node','asset_class'), target_id, ended_at)`, partial unique `uq_document_link_open` `SQL/M099_PermitsDocumentsHolds.sql:255-274`; service `Modules.Assets/Documents.cs:346,353,382`; routes `Api/Endpoints/PermitsDocumentsHoldsR5Endpoints.cs:86-93`.
- Link records type and location: no such columns (M099:255-267).
- Flags: `app.asset_pack_flag` (M008), `AssetService.SetPackFlagAsync` `Modules.Assets/AssetService.cs:328` (pack-on check `:340`, person-only `:331`), list filter `AssetQueryService.cs:55-61`. Reserved labels `lockout required`, `permit required` `Modules.Config/Seed/baseline-config.json:391`.
- No flag definition has an insert path: `platform.pack_flag_definition` has only DDL and entity (G2 shared findings); the person-only guard is `SharedKernel/ProtectedAttributeGuard.cs:9-31`.
- Not found by `no procedure`, `no_procedure`, `without a procedure`, `lockout` (the query is new).

SAF findings:
- SAF-17a: F1 calls AST-12 "Should" (G16); AST-12 is Closed and enforced (PEN-39 records this).
- SAF-17b: the packet cover sheet is PEN-48 (M110); the packet content for a procedure is R6 (SAF-69), so "in the audit packet" is wired in R6.

## Design

- Flags (ruling S7): manifest key `flag_definitions` (SAF-14) provisions `platform.pack_flag_definition` rows for `lockout_required`, `authorized_repair_only` (R4 uses it) and `process_critical` (R4), `applies_to` asset, `protected: true`, family code. A flag is a protected attribute: set by a person through `AssetService.SetPackFlagAsync` only; refused for imports, rules, service accounts and AI (S27) with the audited named refusal.
- Link columns (additive on `app.document_link`): `link_type text null` (choice from manifest list `common`, `specific`) and `location_text text null (max 200)`, write-once through the existing `tg_r3_write_once` pattern. `POST /documents/{id}/links` accepts them (`documents.edit`, existing route; no new route).
- No-procedure list: `GET /assets/no-procedure?siteId=&page=` (`assets.view`, site scoped, read only): assets with flag `lockout_required` set and no live `document_link` to a document of a kind marked `procedure` in `document_kinds`, and no live exception (SAF-18) for the asset (an `energy_exception` pack record on that asset, status locked, not withdrawn in the effective overlay). Response rows: asset id, name, site, flag set by and when. Count also returned for the R6 dashboard tile.
- Asset detail shows status "no procedure" when it qualifies (pack flag chip area, existing).
- Screens: No-procedure list (`safety/no-procedure`, existing list pattern, `assets.view`), links panel on Procedure detail (add and end a link with type and location).
- Audit: existing `assets.documentlink.*` events with type and location in the payload; `assets.packflag.provisioned` (loader writes a definition, platform job record). Retention: no new type. RS: isolation (RLS on every read), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the list is the audit question "which machines need a procedure and have none"; a flag set by an import would make it lie, so it is person-only.
- Rosalie Thibodeaux [SME]: one procedure per press line; listing every press under it must be a picker with search, not twenty forms.

## Acceptance

### SAF-17-AC1: flagged asset with nothing linked is listed (source acceptance)
- **Given** Plant 1 asset "Press 3" with flag `lockout_required` set by Dana on 2027-02-02, no linked procedure and no exception record
- **When** a user with `assets.view` at Plant 1 calls `GET /assets/no-procedure?siteId=<Plant 1>`
- **Then** Press 3 is listed; after linking procedure "LOTO-PRESS-3" (link type specific, location "Press room, bay 3") it is no longer listed

### SAF-17-AC2: an exception removes the asset from the list; withdrawing puts it back
- **Given** Press 4 flagged, no link, and a locked `energy_exception` record on Press 4
- **When** the list is read, then an addendum sets `withdrawn` true on the exception (reason "Condition 6 no longer true")
- **Then** Press 4 is absent first and present after the addendum (the effective overlay is used)

### SAF-17-AC3: flag set by import or rule is refused (negative)
- **Given** an import batch row that sets `lockout_required` on 20 assets, and a rule action `set_field` targeting the flag
- **When** each runs
- **Then** the import row is refused 403 `protected_attribute_person_only` "Only a person can set this flag." with `source import_batch` audited; the rule action is refused `denied_regulated`; no `asset_pack_flag` row is written

### SAF-17-AC4: one procedure covers many assets with type and location
- **Given** procedure "LOTO-PRESS-3" and assets Press 3, Press 5, Press 6
- **When** Marcus links all three with link type common and location text per asset
- **Then** each link shows type and location, `GET /documents/{id}/links` returns three live links, and ending Press 6's link (reason "Press 6 scrapped") keeps the row with `ended_at`

### SAF-17-AC5: tenant and site isolation with negative control
- **Given** a flagged asset at Plant 1 of Alpha, an Alpha user with access to Plant 2 only, and a Bravo administrator
- **When** each calls the no-procedure list for Plant 1
- **Then** the Plant 2 user gets 404 for the site id and sees no rows; the Bravo administrator gets 404; negative controls NC1 (Alpha Plant 1 user, 200 with Press 3) and NC2 (same user links a procedure, 201)

### SAF-17-AC6: audit in the same transaction
- **Given** a link request with a forced audit failure
- **When** it runs
- **Then** no `document_link` row exists; on success one `assets.documentlink.added` row carries link type and location

## Deferred

- The "no procedure" count on the safety dashboard (SAF-70) and the line in the audit packet (SAF-69): R6 reads this query.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
