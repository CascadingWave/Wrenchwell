---
id: SAF-01
title: "Permit templates"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R2"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-01 (Must, Pack-1); CG G1, G2, G8; G3 grounding SAF-01"
tag: PARTIAL
decisions: ["Addendum S1", "Addendum S17 (a), (b), (c), (e), (j), (m)", "Addendum S22", "Addendum S23", "Addendum S27", "SFD3", "D4a", "PD4", "PLT-36", "PLT-37", "Run 9 PEN-34"]
owner-overlap: "PEN-34 (permit engine, Resolved), PEN-03 (minimum wait), SAF-47, SAF-50, SAF-52, SAF-68 (R6), SAF-24 (R1 per-site template permission), SAF-13 (families)"
screens: ["Permit template list and detail (existing Checklists admin pattern, Versions tab extended with the new version fields)"]
components: []
---

# SAF-01 - Permit templates

## Requirement

Full source text: "**Permit templates.** The pack ships empty-by-default templates for confined-space entry and hot work (SAF-47, SAF-50) and lets an administrator define others. Each template has: admin-defined fields, required signer roles, authorized-duration rule, cancel step, link to a work order, hard-stop flag (D4a), retention setting (SAF-68), and offline staleness limit (SAF-52). A change to a template is versioned with an effective date (PLT-36, PLT-37); permits already issued keep their template version. Extension point: core permit engine (CORE GAP G1), PLT-36, PLT-37."

## Grounding

Tag: PARTIAL. REUSE: `fields_schema`, `signer_slots`, `max_duration_minutes`, `cancel_requires_signature`, `retention_months` column, frozen versions kept by each permit, `permit_link`, `legally_required` copied to `hard_stop`, hard-stop protected attribute. NET-NEW: manifest key `permit_templates` and pack ownership, `effective_from`, retention actually applied, per-template offline data, required signer roles beyond five fixed ones, template locked fields.

- Version content columns `M099_PermitsDocumentsHolds.sql:23-37`; frozen trigger `:63`; copy at publish `Wrenchwell.Modules.Work/WorkOrderTemplateService.cs:308`.
- `PackContentMaterializer.cs:41-86` reads seven manifest keys and none for permit templates; `SavePermitTemplate` (`Work.Contracts/ChecklistContracts.cs:513`) has no pack id; `pack_id` immutable `M037:213`.
- `retention_months` read only inside `PermitRules.cs` (24, 50, 81, 92, 98) and contracts; `work_order_permit` is one record type (`system-seed.json:204`), so confined-space and hot work cannot differ.
- Signer roles: only completer, verifier, inspector, approver, acknowledger are enforced (`SignaturesSafety.cs:132`, `WorkAccess.cs:63-70`); any other string is a label (`PermitService.cs:~230`).
- Offline: one org-wide rule `permit_status_staleness_minutes` (`system-seed.json:720-721`; `PermitService.cs:32,121-122`).
- Hard stop guarded as person-only: `WorkOrderTemplateService.cs:178,191`; audit `checklists.permittemplate.hard_stop_changed` (`PermitR5Contracts.cs:14`).

SAF findings: G3 F1-(i) offline limit is one org-wide rule, not per template; (ii) retention setting is stored and never read; (iii) only five signer roles are enforced, "entry supervisor", "attendant", "fire watch", "issuer" are labels; (iv) no mechanism ships a template; no `effective_from` (PLT-36, PLT-37). Core: `pack_id` cannot be set after creation.

## Design

Rulings: S1 (manifest key `permit_templates`, loaded once as additive code), S17 (a), (b), (e), (m), S22, S23, S27. Full data model in `docs/prebuild/FunctionalSpec_Wrenchwell_Safety_R2_Permits_v1.md` section 2. RS: permits are regulated records; the retention path touches the floor.

- Manifest key `permit_templates` read by `PackContentMaterializer` (Retention module, idempotent, kept if the code exists, same pattern as `attribute_definitions`): template code, name, `legally_required`, pack code, selector columns (SAF-50), version body in draft state. The loader stamps `permit_template.pack_id` at insert and a new `pack_template_code` (unique per organization). A shipped template is empty by default: starter fields only, labelled "starter, review by your safety person"; no standards text. A later pack content version adds a new draft version, never edits a published one.
- New columns on `app.permit_template_version` (new migration, number assigned at build): `effective_from date`, `anchor_field text`, `min_wait_condition jsonb`, `cancel_signer_role text`, `duration_required boolean`, `offline_start_allowed boolean default false`, `offline_staleness_minutes int`, `offline_reason text`, `retention_days int`, `program_review_months int`. `fields_schema` entries gain JSON keys `post_sign`, `locked`, `required_when`, `role_code`, `counts_entrants`, with kinds `datetime` and `person` added (no migration for JSON). `signer_slots` entries gain `role_code`.
- Effective date: a published version is chosen at permit creation as the one with the latest `effective_from <= today` in the site time zone; a permit keeps its `permit_template_version_id` for life (already true). Publishing with an `effective_from` in the past is refused 422 `effective_from_past`.
- Required signer roles (S17e): a slot `role_code` must be held by the signer as an active scoped qualification with that `role_code` at the site (same check path as `PermitService.cs:238-240`, extended with role_code per S9); refusal 403 `permit_signer_role_missing`. The five fixed enforced roles keep working.
- Retention (S17a, S23): at cancel the permit is stamped through `IRetentionStamper` with event `cancelled`, period `retention_months` or `retention_days` of the version, never below the registered floor; the version may set at most one of the two (CHECK). Shorter than the floor needs the S23 acknowledgment verb `retention.acknowledge_floor`.
- Permission: template routes keep `checklists.administer` with `.OnAllSites()`; once R1 adds `permits.templates` (S22) the routes use `RequiresAny` of both. Hard stop, selector and offline columns are protected attributes, person-only, never by import, rules or AI (S27), audit `checklists.permittemplate.hard_stop_changed`, `.selector_changed`, `.offline_changed`.
- Audit: `checklists.permittemplate.pack_loaded` when the loader writes a template (platform job record plus audit row, same transaction).
- Screens: existing template detail Versions tab shows the new fields; no new screen.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: a template change that rewrites old permits is the audit finding; the frozen version plus `effective_from` is what lets him show which text was in force on the day.
- Priya Nair [SME]: a pack loader that can overwrite a customer's edited template is a trust failure; the load must keep an existing code and add a draft only.

## Acceptance

### SAF-01-AC1: shipped template is empty and versioned

- **Given** organization Alpha with the confined-space family switched on for site Plant 1 (America/Chicago) on 2027-01-04
- **When** the loader runs the manifest key `permit_templates`
- **Then** template `cse_entry` exists with `pack_id` set, version 1 in draft, no standards text, all fields labelled "starter, review by your safety person", and `checklists.permittemplate.pack_loaded` is written with the template code

### SAF-01-AC2: effective date and version kept (acceptance made concrete)

- **Given** version 1 published with `effective_from` 2027-01-10 and a permit "P-0007" created on 2027-01-12
- **When** an administrator publishes version 2 with `effective_from` 2027-02-01 and a field added, and a second permit "P-0008" is created on 2027-02-02
- **Then** P-0007 still reads `permit_template_version_id` of version 1 and shows no new field, P-0008 uses version 2; publishing version 3 with `effective_from` 2027-01-01 on 2027-02-03 is refused 422 `effective_from_past`

### SAF-01-AC3: role not held is refused (negative)

- **Given** slot 1 of `cse_entry` v1 has `role_code` `entry_supervisor` and user Luis holds no scoped qualification with that role at Plant 1
- **When** Luis signs slot 1 of P-0008
- **Then** 403 `permit_signer_role_missing` ("You do not hold the entry supervisor role at this site"), no signature row, no audit row

### SAF-01-AC4: retention applied per template

- **Given** `cse_entry` v1 with `retention_months` 12 and `hot_work_covered` v1 with `retention_days` 1, both with a registered floor
- **When** P-0008 is cancelled on 2027-02-02 and a hot work permit "P-0009" on 2027-02-03
- **Then** the stamped retain-until dates are 2028-02-02 and 2027-02-04; a version with `retention_months` 6 below a 12-month floor is refused 422 `retention_below_floor` unless acknowledged by a person holding `retention.acknowledge_floor`

### SAF-01-AC5: tenant isolation with negative control

- **Given** template `cse_entry` of Alpha, an administrator of Bravo and an Alpha user whose sites exclude Plant 1
- **When** each calls `GET /checklists/permit-template-versions/{id}` and creates a permit with the template
- **Then** both get 404 with the same body as an unknown id and see no row; negative control NC1 reads it as the Alpha administrator (200), NC2 creates a permit as an Alpha user at Plant 1 (201)

### SAF-01-AC6: protected attribute and automation refusal

- **Given** an AI service account and an import file that sets `legally_required` false on `hot_work_covered`
- **When** the account saves the template and the import runs
- **Then** both are refused 403 and audited `workorders.permit.actor_refused`; the hard stop is unchanged

### SAF-01-AC7: audit in the same transaction

- **Given** the audit writer is forced to fail
- **When** an administrator changes `offline_start_allowed` on a draft version
- **Then** the column is unchanged; without the failure the change writes `checklists.permittemplate.offline_changed` in the same transaction

## Deferred

Per-site template permission (SAF-24) is R1 (S22); retention floors per record type (SAF-68) are verified in R6. Owner: Developer, later rounds.

## Resolution (Run 12 R2)

- Evidence (commits on feature/20261116-wrenchwell-run12): R1 review fixes 2a616a3c; schema 2b640d84 (M119, M120; F668) and M121 in da1e494d; red tests by the QA Engineer subagent before the code 4adb440b (R2b), ea814c5b (R2c), 9fae3bb2 (R2e); code da1e494d (permit engine), 4357adae (board, offline, review, F683 retention), 24d5f24f (permit screens), ba219ab1 (R2e fixes and restored structural rules); E2E fb88706b and its UI-only signing amendment.
- Suites: integration INT/Run12 337/337 at R2c plus R2e 6/6 and Run12.R2*+R1Guard 118/118; permit/hold 365-419, seal/closeout 178, clock 249, retention 115, feed 176, signing 60; structural sweep of every class scanning Permit/Work files green after the fixes; unit 2435; frontend 2159/2159; mobile 920 passed; E2E run12-r2 chain and desktop/phone green with UI signing, run12-r1, run3-r4b, route-sweep-r6 green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
