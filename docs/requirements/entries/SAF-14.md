---
id: SAF-14
title: "Pack rules are data: manifest keys, versioned layouts, signed import"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-14 (F1-A); PLT-37; grounding G1 (SAF-14); G2 shared findings; G5 section 0 items 1 and 2"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S2", "Run 12 Addendum S5", "Run 12 Addendum S23", "Run 12 Addendum S30", "F1 D10", "PLT-37", "PEN-05", "PEN-13", "PEN-15"]
owner-overlap: "PLT-37 (pack content, Closed), PEN-13 (record types), PEN-15 (retention floor), SAF-12, SAF-15, SAF-68 (R6 verifies floors), every Safety row that ships data"
screens: ["Pack content versions (admin, read only list)"]
components: []
---

# SAF-14 - Pack rules are data: manifest keys, versioned layouts, signed import

## Requirement

**Pack rules are data.** Every pack template, checklist, clock, interval and retention default carries a version, a source citation (file and paragraph) and an effective date. A record made under version N keeps pointing to version N. An update does not change an open clock or open permit; moving it is a stated, logged action. Updates can be imported from a signed file in installed mode. Extension point: PLT-37.

Priority (F1 file): Must (Pack-1)

Source (F1 file): CORE PLT-37; DEC PLT-37 STK rule; SME:WF

Open question (F1 file): none

## Grounding

Tag: PARTIAL. REUSE: rule-set and pack content versioning with citation and effective dates, as-of lookup, folder loader with field-named refusal, clock version pinning with a logged move, permit template versions frozen and pinned on the permit, retention `pack_default` policy with content version. NET-NEW: (a) signed-file import, (b) the loader writing the manifest, record types and retention (no production caller today), (c) versioned record layouts with the record pinned to its layout version, (d) the switch row pinning a content version, (e) shipping v2 of a layout or retention default, (f) the manifest keys the Safety pack needs (ruling S1).

- Tables: `platform.pack_content_version` (M002 generated `:263-277`, `uq_pack_content_version (pack_id, version)` `:365`), `content jsonb` added by M089 `SQL/M089_PackRecords.sql:32-33`.
- Loader: `PackLoader.LoadFolderAsync` `BE/Wrenchwell.Modules.Rules/RulesService.cs:168` reads `*.pack.json`; `Parse` throws `PackContentException(file, field, ...)` `:208-232`; idempotent on (pack, version) `:272-277`; its INSERT `:280` writes no `content` and registers no record type.
- Manifest path has no production caller: `SystemSeeder.RegisterPackContentAsync` `Wrenchwell.Data/Setup/SystemSeeder.Packs.cs:23-58`; callers are tests only (`R2PackSupport.cs:252`, `R3SigSupport.cs:450`, `R7FixTests.cs:250`).
- Insert-once: `ON CONFLICT (code) DO NOTHING` `SystemSeeder.RecordTypes.cs:98`; pack_default policy only version 1 `SystemSeeder.Packs.cs:114-115`.
- Materializer keys today: `record_types`, `packet_required_items`, `attribute_definitions`, `transaction_types`, `signature_meanings`, `identity_verification_methods`, `certification_types`, `signature_slot_rules`, `status_clearance_rules`, `identity` `Modules.Retention/PackContentMaterializer.cs:43-85`.
- Pins already built: permits `permit_template_version_id` (M099:87), clock instances keep their version and move by the logged `POST /clocks/instances/{id}/version-changes` `Api/Endpoints/ClockEndpoints.cs:51-52`.

SAF findings:
- SAF-14a: F1 says updates import "from a signed file in installed mode"; nothing verifies a signature; no egress is allowed (D30), so a file on disk plus offline verification (ruling S2).
- SAF-14b: "a record made under version N keeps pointing to version N" is true for permit templates, clocks and checklist templates and false for pack record layouts and `pack_switch`.
- SAF-14c: "an update does not change an open clock or open permit" holds by design; the logged move exists for clocks only (a permit move action is R2).
- SAF-14d: `pack_switch.content_version_id` exists (M006:41) and is never set (`PackSwitchService.cs:94-98`).

## Design

Full manifest, loader and record-extension definitions are in `docs/prebuild/FunctionalSpec_Wrenchwell_Safety_R1_ProcedureLibraryAndFoundation_v1.md` sections 2, 4 and 5; this entry fixes the behaviour.

- Manifest keys (ruling S1), all additive: `notices`, `flag_definitions`, `record_layouts`, `document_kinds`, `permit_templates`, `checklist_templates`, `qualification_requirements`, `clock_templates`, `review_task_templates`, `visibility_rules`, `notification_types`, `dashboard_tiles`, `report_definitions`, `role_templates`, plus the existing keys. R1 builds the handler registry, the schema validation of all keys and the handlers for keys whose target exists in R1 (`notices`, `flag_definitions`, `record_layouts`, `document_kinds`, `qualification_requirements`, `notification_types`, `role_templates`, and `retention` inside `record_types`). A key whose handler belongs to a later round (R2 `permit_templates`, R3 `clock_templates` and `review_task_templates`, R4 `checklist_templates`, R6 `visibility_rules`, `dashboard_tiles`, `report_definitions`) is validated, and a file that uses it is refused "key X has no handler in this build" until that round registers it, so nothing is silently ignored.
- Loader: `PackLoader.WriteAsync` becomes the one production path: verify (if signed) then parse then validate everything (all problems named by file and field) then, in one transaction, write `platform.pack_content_version` with `content` and a SHA-256 of the canonical content, run the key handlers, and call `SystemSeeder.RegisterPackContentAsync`. Same (pack, version) with a different hash is refused `pack_content_changed_in_place`. Same hash is a no-op.
- Versioned upsert: a record layout is appended to `rules.record_type.layouts` (jsonb array, append-only, a trigger refuses editing or removing an element) with `current_layout_version`; `rules.retention_policy` gets a new `pack_default` policy version n+1 whose `source_floor` may be raised but never lowered below version n; stamps already written are never changed (existing monotonic stamp trigger).
- Records keep version N: `app.pack_record.layout_version` is stamped at create from the layout in force at the site; edits validate against the record's own layout version.
- Switch pins content: `pack_switch.content_version_id` is stamped at switch-on with the content version in force.
- Open clocks and permits are not moved by a new version (tests assert it; the logged move for clocks already exists).
- Signed import (ruling S2): `Wrenchwell.Tools import-pack <file> <sig>` verifies a detached signature over the exact file bytes with ECDSA P-256 / SHA-256 using built-in .NET crypto against a licensee-configured public key list; installed mode only; no key configured means refusal; folder load of shipped packs stays unsigned. No egress.
- Audit (platform job records): `platform.packcontent.loaded`, `platform.packcontent.refused`, `platform.packimport.imported`, `platform.packimport.refused`, `records.recordtype.layout_added`, `records.retentionpolicy.pack_version_added`. Retention: `platform` job records follow the existing platform job record type. RS: retention (new loader path touches floors), external content and signatures.
- Screen: Pack content versions (list of versions per pack: version, citation, effective dates, status, signed key id, hash prefix), read only, `configuration.view`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a record must point to the version it was made under; an update must never silently change what an auditor already saw.
- Priya Nair [SME]: the signed import is only as good as the key the licensee configures; with no key configured the import must refuse, not fall back to trusting the file.
- Imani Broussard [SME]: nothing in a pack file may be generated or edited by AI; the import path is a person with the key.

## Acceptance

### SAF-14-AC1: every template carries version, citation and date; record keeps version N (source acceptance)
- **Given** content version 1 of pack `safety_energy_control` (effective 2027-01-01, citation "starter structure") with record type `energy_exception` layout version 1, and organization Alpha switched on at Plant 1 on 2027-02-01
- **When** Dana creates exception record "EXC-0001" on 2027-02-10, then content version 2 (layout version 2 adding field `note`, effective 2027-03-01) is loaded and Dana creates "EXC-0002" on 2027-03-05
- **Then** EXC-0001 shows `layout_version` 1 and validates edits against layout 1 (field `note` refused as unknown), EXC-0002 shows `layout_version` 2 and accepts `note`; `records.recordtype.layout_added` is audited once for version 2

### SAF-14-AC2: signed file imports, unsigned or wrongly signed is refused (negative)
- **Given** installed mode with public key id "licensee-2027" configured, a pack file `energy.pack.json` and its detached signature made with the matching private key
- **When** the operator imports it, then imports the same file with one byte changed, then imports it with no key configured
- **Then** the first succeeds (`platform.packimport.imported`); the second is refused "The signature does not match this file." (`pack_signature_invalid`) and nothing is written; the third is refused "No public key is configured for signed import." (`pack_import_no_key`); each refusal writes `platform.packimport.refused`

### SAF-14-AC3: loader refuses a bad file naming the field, writes all or nothing
- **Given** a pack file whose `record_layouts[0].fields[2].kind` is "money" and whose `retention` basis is missing
- **When** the loader runs
- **Then** it fails with both problems named (`record_layouts[0].fields[2].kind` "money is not a field kind", `record_types[1].retention.basis` "is required") and writes no content version, no record type and no policy

### SAF-14-AC4: a floor can rise but never be lowered; open clock untouched
- **Given** record type `energy_exception` with pack_default retention floor 36 months (version 1) and an open regulated clock instance on layout version 1 content
- **When** content version 2 declares floor 24 months, and later content version 3 declares floor 48 months
- **Then** version 2 is refused `retention_floor_lowered` "A newer version cannot lower the retention floor of a retained record type (36 months)"; version 3 lands as policy version 2 with floor 48 months; the clock instance still points to its original template version and its due date is unchanged

### SAF-14-AC5: same version, different content refused; idempotent reload
- **Given** content version 1 loaded with hash H1
- **When** the same file is loaded again, then a file with version 1 and different content is loaded
- **Then** the first is a no-op (no new rows, no event), the second is refused `pack_content_changed_in_place`

### SAF-14-AC6: unknown key or key without a handler is refused, not ignored
- **Given** a file with a key `permit_templates` before R2 registers its handler, and a file with an unknown key `procedure_text`
- **When** the loader runs
- **Then** the first is refused "key permit_templates has no handler in this build", the second "key procedure_text is not a manifest key"

### SAF-14-AC7: tenant isolation and switch pin
- **Given** content version 2 in force and Alpha switching the pack on 2027-03-10; organization Bravo with the pack off
- **When** Alpha's switch row is read, and Bravo's administrator calls `GET /packs/content` and creates a record of `energy_exception`
- **Then** Alpha's `pack_switch.content_version_id` is version 2; Bravo's create answers 404 (same body as an unknown type); negative controls NC1 (Alpha lists versions, 200) and NC2 (Alpha creates, 201)

### SAF-14-AC8: audit in the same transaction
- **Given** a load in which the registration step is forced to fail after the content row insert
- **When** the loader runs
- **Then** the whole load rolls back (no `pack_content_version` row) and only `platform.packcontent.refused` is recorded in its own transaction

## Deferred

- Handlers for keys owned by later rounds (R2, R3, R4, R6) are registered by those rounds; this round delivers the registry and schema.
- Production key distribution and rotation procedure for licensees: owed human check (operator runbook); counsel review of "signed" wording: ruling S30.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.

- Disposition marker: live-auth-owed - the signed pack import (licensee ECDSA key, installed mode) is proven by unit and integration tests through the Tools entry point only; no live import was run on an installed deployment.
