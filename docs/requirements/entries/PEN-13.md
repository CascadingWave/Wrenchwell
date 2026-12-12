---
id: PEN-13
title: "Pack record type registry (hook)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: "run3, run9"
slice: "S2 hook; K (Run 9 R2 amendment)"
round: "R2"
status: Resolved
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator Deferred part (R7, F131): the record-type catalog column closing_statuses is not built - nothing evaluates it (the work order closing anchor is event-based), so an unread column would be dead data; AC2 is met through the work order record type (R6b)."
source: "Runs/Run3/work/s2_rows.md (Module K hooks); Module K PEN-13 (1a-S); decision PK8; CG-09; Addendum v1 D17"
parent: "PEN-13 (Module K). Build now: registration call and the regulated flag; pack-defined fields and status list deferred to Run 9."
decisions: ["Addendum D17", "PK8", "BR D10", "Run 9 Addendum D1", "Run 9 Addendum D6", "Run 9 Addendum D9", "Run 9 Addendum D28", "Run 9 Addendum D30"]
owner-overlap: "WOM-30 addenda rule reads the regulated flag, WOM-49 retention, WRQ-07 spam record type, comments"
screens: []
components: []
---

# PEN-13 - Pack record type registry (hook)

## Requirement

Full source text: "**Pack record type registry.** A pack can register record types as data: fields, signature level (PEN-14), retention setting (WOM-49), status list, whether the record is **regulated** (closed records take addenda only, WOM-30), and which statuses close it. A registered type gets audit, retention, export and legal hold from the core with no new code. **Acceptance:** a test pack registers a \"corrective action\" type; records of it can be created, signed, closed, amended by addendum only, exported and held"

Run 3 cheap form (Addendum D17): (a) work orders, requests and comments register as record types in the existing Retention Record Type catalog through the same registration call a pack would use; (b) two nullable columns are added to the catalog: `regulated` (bool, default false) and `closing_statuses` (text[]); (c) the addenda-only rule (WOM-30) reads the `regulated` flag of the type, not the literal type work order; (d) the export and audit packet paths enumerate the catalog. No generic pack record table; pack-defined fields and status lists are deferred to Run 9.

REUSE: `Wrenchwell.Modules.Retention` Record Type catalog (Code, OwningModule, TableName, TriggerEvent, PurgeSupported), versioned policies, stamps, legal holds, screens SCR-AUD-005 to 009; `rules.record_type` seeded in system-seed.json; `SchemaCatalogExtras` rows [V grounding_A sections 1 and 3, grounding_B2 0.1]. NET-NEW: the two columns (additive migration, no rewrite of S1 tables) and the registration of the S2 types. Screens: none new; the types appear on SCR-AUD-005 and legal hold on SCR-AUD-007. Permission area: audit/records (existing). RS: retention and export.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: closed regulated records take addenda only; the flag must be data so a pack cannot be forgotten by a code check [V grounding_B2].
- Priya Nair [SME]: registering an unknown table name must fail at startup or seed, not silently [V].
- Cost is small and additive to an S1 table; the value is avoiding hard-wiring now [V grounding_B2].
- Whether pack types may define their own fields is [U] and deferred to Run 9.

## Acceptance

### PEN-13-AC1: S2 types are in the catalog

- **Given** the Run 3 system seed
- **When** an administrator opens SCR-AUD-005 Record types
- **Then** work order, request and comment appear with their retention period and trigger event, registered through the shared registration call

### PEN-13-AC2: Regulated flag drives addenda-only (negative)

- **Given** a test fixture type registered with regulated true and a closing status
- **When** a record of it reaches the closing status and a user edits a field
- **Then** the edit is refused, a dated addendum with a reason is offered and stored, and `records.recordtype.registered` was audited at registration

### PEN-13-AC3: Registered type gets hold and export

- **Given** a registered type
- **When** a legal hold is placed and the record export runs
- **Then** the record shows in retention status (SCR-AUD-007), the hold blocks purge, and the export includes it with no new type-specific code

### PEN-13-AC4: Unknown table refused

- **Given** a registration naming a table that does not exist
- **When** the seed or startup runs
- **Then** it is refused with a clear message and nothing is registered

### PEN-13-AC5: Tenant isolation

- **Given** policies and holds of organization A
- **When** an organization B administrator opens the registry screens
- **Then** B sees only B's policies and holds, and A's ids answer 404

## Out of scope here

Pack-defined fields, status lists and signature level per type (Run 9); generic pack record table.

## Open questions

- None; the minimum form is set by Addendum D17.

## Test notes

backend: registration call, flag-driven addenda rule using a test fixture type. api: 404 across organizations. Structural: no literal type check in the addenda rule.

## Run 9 amendment

Round R2 (K2). Status reopened: the Run 3 hook closed with a flag and a registration call; the Run 9 acceptance ("a test pack registers a corrective action type; records of it can be created, signed, closed, amended by addendum only, exported and held") needs the generic tables below. Earlier text above is kept unchanged. Source: K file row PEN-13 (Must, 1a-S), CG-09; F2 CG1, F3 CG1, F5 CG11; FDA-39, 40, 44; REF-41, 65; REC-50. Open question in K: none. Decisions: Addendum D1, D6, D9, D28, D30.

### Remaining work (what Run 3 did not build)

1. Generic tables `app.pack_record`, `app.pack_record_addendum`, `app.record_signature` (D6). Work-order tables stay as they are.
2. Catalog columns on `rules.record_type` (additive): `fields_schema jsonb`, `status_list jsonb` (array of {code, label, closing}), `signature_level text` (default level, PEN-14), `pack_code text` (null for core types).
3. A reader `IRecordSeal` in `Retention.Contracts` that reads `rules.record_type.regulated`; the work-order addendum rule (`AddendumRules.Allowed`) and the new pack record service both call it. This makes clause (c) of the Run 3 text true (it was not: see SAF-13a).
4. Export: the single-record export gains a catalog-driven branch for pack types (SAF-13c). The record packet for pack records waits for PEN-48 (R7).
5. A runtime registration path from pack content (SAF-13d): the same `RegisterRecordTypesAsync` JSON overload, called by the pack content loader at pack switch-on and by the seeder; no customer-facing endpoint registers a type.

### Grounding (Run 9)

Tag: PARTIAL. REUSE: catalog table and registration call, hold (`RecordExistsAsync` resolves any registered table), table-registration rule, audit writer, retention stamper. NET-NEW: pack record, addendum and signature tables, the field and status columns, the seal reader, the export branch.

- `rules.record_type` M006 `M006_RetentionRulesConfiguration.generated.sql:114` (no org_id; `uq_record_type_code` only on code, line 279); `regulated` added at M032 `M032_RetentionRecordTypes.sql:19`.
- Registration: `Wrenchwell.Data/Setup/SystemSeeder.RecordTypes.cs:31` (typed) and `:104` (JSON overload); only caller `SystemSeeder.cs:70`.
- Addenda rule hard-wired to work orders: `Wrenchwell.Modules.Work.Contracts/AddendumContracts.cs:84` `AddendumRules.Allowed(string orderStatus) => orderStatus == WorkOrderStatuses.Closed`, called at `Wrenchwell.Modules.Work/WorkOrderAddenda.cs:88`.
- Hold already catalog-driven: `RetentionService.cs:345` `PlaceHoldAsync`, `RecordExistsAsync` ~`:376` (reads `rules.record_type.table_name`).
- Export hard-coded list: `Wrenchwell.Modules.Exports/ExportService.cs:32` `RecordTables`; packet is work-order SQL `RecordPacketService.cs:36,156,323`.
- Delete guard resolves the record type by table name: `M001_Foundations.sql:92` `SELECT * INTO rt FROM rules.record_type WHERE table_name = ...`. With several pack types on one shared table this picks an arbitrary row. Pack records are `purge: false` with no DELETE grant, so the guard never fires on them; enabling purge for pack records is Deferred.

SAF findings carried for this row (all six): SAF-13a regulated flag is read by nothing; WOM-30 is hard-wired to work orders. SAF-13b addendum and correction tables and `app.signature` are work-order bound (`work_order_id NOT NULL`, closed `subject_type` list). SAF-13c export and packet do not enumerate the catalog. SAF-13d the registration is a seed-time C# static, no runtime path. SAF-13e registration needs an existing table; fields and statuses have no column; `trigger_event` is a closed CHECK of 7 and `closing_statuses` was dropped from M032. SAF-13f stale doc text (the catalog also has `follows_record_type_id` and `follows_column`).
New finding SAF-13g (this writer): `rules.record_type` has no `org_id`, so a pack's type definitions are catalog data visible to every tenant, while Addendum D1 says registries are tenant tables. Resolved without changing D1 or D6: definitions are shared catalog data (as the seeded types already are) with `pack_code`; the per-organization effect is gated by the dated pack switch (`app.pack_switch`), and the type list and create route answer 404 (same body as an unknown type) when the caller's organization does not have that pack switched on. The per-organization signature level is a tenant table (PEN-14).

### Design

- Tables (all tenant tables per conventions: composite PK (org_id, id), UUIDv7 CHECK, FORCE RLS, `ww_tenant_isolation`, grants SELECT, INSERT, UPDATE with no DELETE, `tg_bump_row_version`, `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys`, index on every FK):
  - `app.pack_record`: org_id, id, record_type_id (FK `rules.record_type`), site_id (FK to the site table, NOT NULL), asset_id and location_node_id (nullable links, used by PEN-16 linked anchors), title, status, fields jsonb, record_version int (bumped on every field change, read by signatures), closed_at, closed_by, sealed_regulated boolean (snapshot of the type flag at close, as the work order does), audit columns. Immutable columns: record_type_id, site_id.
  - `app.pack_record_addendum`: org_id, id, pack_record_id (FK), seq (unique per record), kind (field_change, note, calc_recompute), field_code, old_value jsonb, new_value jsonb, reason (3 to 1000 characters), calc_run_id (nullable, set by PEN-17), signature_id (nullable FK to `record_signature`). Append-only: UPDATE and DELETE refused by trigger.
  - `app.record_signature`: org_id, id, pack_record_id, record_version, signer_user_id, signer_name_printed, meaning, signed_at, level (simple, part11), auth_method (same CHECK list as `app.signature`), record_hash bytea (32 bytes), hash_alg text default `sha256-jcs`, signed_content jsonb, actor_kind text with `CHECK (actor_kind = 'human')` (D9 database backstop), session_id nullable and slot_no nullable (reserved for PEN-20, PEN-21 in R3). CHECK `ck_record_signature_part11_method` (level part11 needs `credential_and_second_factor`). Fully immutable after insert.
- Record types: three new entries in `system-seed.json`: `pack_record` (module records, table `app.pack_record`, event created, purge false, regulated false), `pack_record_addendum` and `record_signature` (both follow `pack_record` through `pack_record_id`, purge false, regulated true). Each pack type is a `rules.record_type` row with table `app.pack_record` registered by the pack content loader; statuses, fields and `regulated` come from the pack data. The three tables are exercised by the table-registration structural test (`Run7RoundR4RegistrationTests`).
- Service: `PackRecordService` in the Retention module (owner of the catalog); the signing ceremony (password and second factor) is reached through a new interface `ISigningCeremony` in `Work.Contracts`, extracted from `SignatureService` with unchanged behaviour. Level comes from PEN-14. Closing sets `closed_at`, copies the type's `regulated` into `sealed_regulated`, and calls `IRetentionStamper` with trigger event closed (types with no closing status stamp on created).
- Rules: while a record is open, fields are edited in place (row_version conflict gives 409). Once a closing status is reached, edits are refused and only addenda are accepted. A regulated type cannot be reopened. A non-regulated closed record can be reopened by `pack_records.administer` with a reason. A regulated type accepts an addendum only after a closing status. Fields are validated against `fields_schema` (kinds text, decimal as string with declared scale per D3, date, bool, choice).
- Endpoints (area `pack_records`, a new permission area; verbs view, create, edit, sign, administer reuse existing verb words, so no CHECK widening; places listed in conventions section 5): `GET /pack-records/types` (view), `POST /pack-records` (create, `.RequiresOperationId()`), `GET /pack-records` and `GET /pack-records/{id}` (view), `PATCH /pack-records/{id}` (edit), `POST /pack-records/{id}/status` (edit), `POST /pack-records/{id}/sign` (sign), `POST /pack-records/{id}/reopen` (administer), `POST /pack-records/{id}/addenda` (edit), `GET /pack-records/{id}/effective` (view; fields overlaid with addenda). Existing `GET /records/record-types` (records.view) adds the pack columns.
- Audit events (module.entity.transition, same transaction, constants in a new `PackRecordEvents` class in `Retention.Contracts`, listed in `docs/audit/event-catalog.md`): `records.packrecord.created`, `records.packrecord.updated`, `records.packrecord.status_changed`, `records.packrecord.closed`, `records.packrecord.reopened`, `records.packaddendum.added`, `records.packsignature.signed`. Type registration stays a `platform.platform_job_record` row (`records.recordtype.registered`).
- Retention record types: as above; pack types carry their own retention through a `pack_default` policy row written at registration (PEN-15 adds the floor).
- Screens (existing list and detail patterns inside a lazy `records` route, `ui_reviewed: auto`): Pack record list, Pack record detail (form built from `fields_schema`, status action, addenda list, signature action). The record types screen SCR-AUD-005 shows the new columns.
- Protected attributes: none; `regulated` and `signature_level` on a type are pack data, changed only by a pack content version, never by AI (D30).
- RS items: isolation (RLS and the pack-switch gate), audit, retention, export, signatures (hash and level), AI refusal (an AI actor or service account cannot change the status of, sign or close a pack record; D9, D30).

### SME lens notes (Run 9, AI lenses, no legal or compliance sign-off)

- Walter Fontaine [SME]: a closed regulated record must answer an auditor with the original plus dated addenda, never an overwritten value; the overlay view must show both.
- Priya Nair [SME]: the generic table must not become a back door for another tenant's pack types; the 404 for a pack that is off must be the same as for an unknown type.

### Acceptance (Run 9)

#### PEN-13-AC6: test pack, full life of a record
- **Given** organization Alpha with `test_pack` switched on from 2027-01-04, a registered type `test_pack_corrective_action` (regulated true, statuses open, in_review, closed with closed as the closing status, signature level simple) and a user with `pack_records.create`, `edit` and `sign` at site Plant 1 (time zone America/Chicago)
- **When** the user creates record "CA-0001" with fields {cause: "Seal worn", due: "2027-03-15"} on 2027-03-01, moves it to in_review, signs it with the meaning "approved", moves it to closed on 2027-03-10, then adds an addendum with reason "Due date corrected after supplier reply" changing due to "2027-04-15"
- **Then** the record shows status closed with `closed_at` 2027-03-10, `sealed_regulated` true, one `record_signature` at record_version 2 with a 32-byte hash and `hash_alg` `sha256-jcs`, the stored `fields` still read due "2027-03-15", `GET /pack-records/{id}/effective` shows due "2027-04-15", and the audit has created, status_changed (twice), packsignature.signed, closed and packaddendum.added rows

#### PEN-13-AC7: closed regulated record refuses edits (negative)
- **Given** the closed record of AC6
- **When** the user sends `PATCH /pack-records/{id}` with cause "Gasket worn", and then `POST /pack-records/{id}/reopen`
- **Then** both answer 409; the edit says "This record is closed. Add an addendum with a reason instead of editing it." (code `record_sealed`) and the reopen says "A regulated record cannot be reopened." (code `record_sealed_regulated`); no row changes and no audit row is written for either refusal; an addendum on an open (not yet closed) regulated record is also 409 `addendum_requires_closed`

#### PEN-13-AC8: pack off or other organization gives the same 404 (isolation, negative control)
- **Given** record "CA-0001" of Alpha, an administrator of organization Bravo that has no `test_pack`, and an Alpha user whose sites do not include Plant 1
- **When** each calls `GET /pack-records/{id}` and `POST /pack-records` with type `test_pack_corrective_action`
- **Then** both get 404 with the same body as an unknown id and see no row or count; the negative control NC1 reads the same record as Alpha's site user (200) and NC2 creates a record as Alpha (201), proving the 404 comes from the guard and not from a broken route

#### PEN-13-AC9: audit in the same transaction and idempotent create
- **Given** a create request with `X-Client-Operation-Id` 0192f0aa-1111-7000-8000-000000000001
- **When** it is sent twice, and a second case forces the audit writer to fail
- **Then** the first pair gives one record (second call returns the same record, 200) and one `records.packrecord.created` row; in the failing case no `app.pack_record` row exists (audit failure rolls back the change)

#### PEN-13-AC10: held and exported with no type-specific code
- **Given** the closed record of AC6
- **When** an administrator places a legal hold on it by record id and runs the single-record export
- **Then** the hold is accepted (`RecordExistsAsync` finds `app.pack_record`), the export contains the record, its addenda and its signature, and a purge attempt through the guard is refused (record type not purgeable)

#### PEN-13-AC11: concurrent edit (concurrency)
- **Given** an open record at row_version 3 opened by two users
- **When** both save different fields within the same second
- **Then** the first save succeeds, the second gets 409 with the current version, and exactly one `records.packrecord.updated` row exists for version 4

#### PEN-13-AC12: field validation and AI refusal (negative)
- **Given** a decimal field with scale 2 and an actor kind of AI or service account
- **When** a user sends cost "12.345", and the AI actor tries to change status or sign
- **Then** the first is 422 `fields_invalid` ("cost allows 2 decimal places"); the second is 403 and no signature row exists (the table CHECK also refuses actor_kind other than human)

### Deferred

- Purge of pack records (`purge_supported` true): the delete guard looks the type up by table name (see the delete guard evidence line above) and would need a replaced function that reads the row's `record_type_id`; not enabled in Run 9. Owner: a later run that ships a pack asking for purge.
- Record packet (RPT-17) for pack records: built by PEN-48 in R7.

## Resolution (Run 9 R2)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 024c545 (QA, before the code) and e0b5d4c (attribute list); code 677f34a (M089-M094, pack records, record signature, levels, retention floor and anchors, attributes and zone corrections, pack transaction types), 63b70ef (test repairs at their cause, K579), e0b5d4c (screens), the close-out commit after it (attribute list, sweep link).
- Suites: unit 2211/2211; structural full 1213/1214 then the one red (route sweep link) fixed and 90/90 re-run; integration Run9 408/408, broad slice (retention, records, signatures, closeout, addenda, export, inventory, stock, site schedule, assets, isolation, identity, grants, provisioning) 2186/2187 (R9-F1 pre-existing, order-dependent); frontend unit 1842/1842; E2E run9-r2 4/4 three times (first pass 4/4 after the spec and attribute-list fixes), @phone pass, run9-r1 3/3, route sweep 2/2, chains records-r2, assets-r4, run5-r1 21/21; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- This entry: Purge of pack records stays Deferred (shared-table delete guard; pack record types are purge false), K581.
