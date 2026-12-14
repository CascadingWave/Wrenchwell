---
id: PEN-32
title: "Record-type and field-level visibility (oracle-free seam)"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R4"
status: Resolved
source: "Module K PEN-32 (Should, Later); CG-26; F1 G13; SAF-65; grounding K4 PEN-32"
tag: PARTIAL
decisions: ["Addendum D14", "Addendum D1", "Addendum D28", "Addendum D30"]
owner-overlap: "PLT-16 (permission per action and per site), PEN-13 and R2 pack records (the only users of the seam in this run), PEN-31 (Operator and Driver hides), PEN-33 (external account scope reuses the seam), PEN-19 as-signed view"
screens: ["scr-idn-visibility-rules (new thin list and detail)"]
components: ["IRecordVisibility (new seam, Access.Contracts)", "app.visibility_rule (new)", "AccessEvaluator (read-only extension)"]
---

# PEN-32 - Record-type and field-level visibility

## Requirement

Full source text: "**Record-type and field-level visibility.** A record type (for example a safety incident) can be visible only to named roles; a field can be hidden from a role. Extends PLT-16 (per action and per site)". Priority: Should (Later). Open question: none.

## Grounding

Tag: PARTIAL.

- REUSE: permission per area, action and site; cost fields omitted by verb; comment visibility per record; the site 404 rule. NET-NEW: record-type visibility for pack record types and per-field masks by role as data.
- Permission model: `platform.permission` seeded from system-seed.json (`permission_areas` lines 13-20, `area_actions` from :23); roles `app.role` and `app.role_permission` (M004:162,177); grants `app.role_assignment` with `site_scope_id` (M004:212); evaluator Modules.Access/AccessEvaluator.cs:17 (keys `area.action` mapped to a SiteSet; grants also from teams M024 and delegations).
- Masks by verb in code per service: cost omitted without `work_orders.view_costs` (WorkOrderService.cs:631; WorkOrderPartLines.cs:177; WorkOrderTimeEntries.cs:283,367; WorkOrderListQuery.cs:250; WorkOrderApprovals.cs:289; WorkExports.cs:34; Reporting/RecordPacketService.cs:321,356,386; ReportAccess.cs:61).
- Record-level precedent: `comments.view_internal` (Modules.Work/CommentViews.cs:127; CommentService.cs:336 throws NotFound). Site 404 rule: Modules.Work/WorkAccess.cs:47-50 `EnsureVisibleAsync` throws NotFoundException; the same in AssetAccess.cs:55, InventoryAccess.cs:53, PurchasingAccess.cs:74.
- Record types are not permission areas (areas are fixed module names); not found by "record_type" in AccessContracts.cs.

SAF findings for this row:

- SAF-K4-13: PLT-16 core text carries "view cost and labor rates ... separate from view"; the Closed PLT-16 entry quotes the older eight-action row. The cost verb `work_orders.view_costs` exists only in work_orders; inventory cost reuses it (InventoryAccess.cs:50). This row does not add cost verbs.
- SAF-K4-14: no mask is data today; every mask is hand-coded against a verb. The seam is net-new infrastructure, which D14 accepts, and the hand-coded masks are not rewritten (RS).
- SAF-K4-15: the Auditor baseline role gets view on all areas (TenantProvisioning.cs:60-61), so a hidden type would stay visible to Auditor unless the mechanism subtracts. Ruling in this entry: the Auditor, the Administrator and external accounts are subject to the rule like any role (RS).

## Design

Data (D14): one new table `app.visibility_rule` in the R4 migration (number assigned at build). Columns: `org_id`, `id` (UUIDv7), audit columns, `row_version`; `subject_kind text` CHECK in ('record_type','field'); `subject_code text NOT NULL` (the pack record type code); `field_code text` (set only when subject_kind is field); `role_id uuid` FK `(org_id, role_id)` to `app.role`; `effect text` CHECK in ('visible_only','hide'); `source text` ('pack','admin'); `retired_at`, `retired_by`. Allowed combinations (CHECK): record_type with visible_only; field with hide. Semantics: if a record type has any live visible_only rows, only the named roles see the type; a field with a live hide row for one of the viewer's roles is removed for that viewer. A person with several roles sees the type if any role is named, and sees a field unless every one of their roles hides it. Never deleted (no DELETE grant), composite PK `(org_id, id)`, FORCE RLS `ww_tenant_isolation`, standard triggers, `tg_immutable_keys` on subject and role columns, entity partial, `SchemaCatalogExtras` row, retention record type `visibility_rule` (event created, purge false).

Seam: `IRecordVisibility` in Access.Contracts, implemented in Modules.Access beside `AccessEvaluator`, reading the viewer's roles through the same grant resolution (role assignments, teams, delegations):

- `CanSeeRecordTypeAsync(typeCode)`; `ApplyTypeFilter(IQueryable<T>, typeSelector)` which adds `WHERE type_code NOT IN (hidden types)` to the query itself, so a hidden row is never read; `HiddenFieldsAsync(typeCode)`; `MaskFields(dictionary)`.
- Oracle-free contract (what the tests pin): a hidden record by id, a child of a hidden record (addendum, signature, as-signed view, timeline entry) and an unknown id all answer the same 404 with the same problem code and body; lists, total counts, facet counts, page counts, search results and suggestions, sort and filter never include a hidden record; an unknown type code and a hidden type code answer the same 404; a hidden field is absent from responses, exports, filters, sort and search, and writing it answers the same 422 as an unknown field name. Same query shape for hidden and missing; no timing claim beyond that.
- Applied by the pack record service (R2) and by whatever pack-record reads R3 to R5 add (record signatures, holds, certifications): they call the seam rather than their own checks. Existing hand-coded masks and site rules are not rewritten (RS); the Run 3 cost masks and `comments.view_internal` stay as built.
- Audit viewer and exports (RS, conservative): audit rows whose entity is a hidden record are filtered from the audit viewer for a viewer who cannot see the record, because the entity id would otherwise reveal existence; the organization-wide tenant export (PLT-03) is not per-viewer and stays complete.
- A visible_only rule must name at least one role; the rule administrator (`roles.administer`) manages rules without seeing records.

Endpoints: `GET /visibility-rules` `roles.view`; `POST /visibility-rules`, `PUT /visibility-rules/{id}`, `POST /visibility-rules/{id}/retire` `roles.administer`. Rules take effect on the next request (no cache). Pack content seeds rules through the pack content loader when the pack is switched on (D1); no pack content ships (D30).

Audit events (same transaction): `access.visibilityrule.created`, `access.visibilityrule.updated`, `access.visibilityrule.retired`. A refused read of a hidden record writes no audit row (it would be an existence oracle in the audit viewer); the aggregate count of such refusals is a metric only. Protected attributes: none; AI has no path to change a rule (roles.administer is a person-only verb).

Screens: `scr-idn-visibility-rules` list and detail in the lazy identity admin children, key `roles.view`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Priya Nair [SME]: the first thing an auditor tests is whether a hidden record can be inferred from a count or a 403; answering 404 and filtering inside the query is the only safe form.
- Walter Fontaine [SME]: a safety incident visible to the safety lead only must also be hidden from the Auditor role unless the company names it; the Auditor is not an exception by default.

## Acceptance

### PEN-32-AC1: Hidden type answers like a missing record

- **Given** test_pack record type "safety_incident" with a visible_only rule naming role "Safety Lead", incident SI-0007 recorded on 2026-11-20, a Supervisor not in that role and a Safety Lead
- **When** the Supervisor requests SI-0007 and a random UUID, and the Safety Lead requests SI-0007
- **Then** the Supervisor gets 404 with the same status, problem code and body as the random UUID (apart from the trace id), and the Safety Lead gets 200

### PEN-32-AC2: Counts, filters and search never include it

- **Given** three incidents and five other pack records, a Supervisor outside the rule
- **When** they list, count, filter by status, search by "SI-0007", request facets, page past the end and export their list
- **Then** every total equals the value computed as if the three incidents did not exist, search returns nothing for the number, and the export contains no incident row (negative control: the Safety Lead sees eight)

### PEN-32-AC3: A field hidden from a role

- **Given** field "injured_party_name" with a hide rule for role Technician on record type "safety_incident" visible to Technicians
- **When** a Technician reads a record, filters by the field, and tries to write it
- **Then** the key is absent from the response and the as-signed view, filtering answers 422 `unknown_field` identical to a nonexistent field, and the write answers the same 422

### PEN-32-AC4: Auditor and administrator are subject to the rule (negative)

- **Given** the same visible_only rule and a user holding the Auditor role, and an Administrator not named
- **When** each requests SI-0007
- **Then** both get 404; after the rule is updated to name Auditor, the Auditor gets 200 and the Administrator still 404 while still able to edit the rule

### PEN-32-AC5: Tenant isolation with a negative control

- **Given** organization A's rule and incident ids and organization B's Administrator and Safety Lead
- **When** B reads or edits A's rule and requests A's incident
- **Then** both answer 404 with the unknown-id body; an A rule hides nothing in B (the same type code is visible in B); negative control: A's Safety Lead sees the incident

### PEN-32-AC6: Audit in the same transaction, no cache

- **Given** an administrator creating a rule on 2026-11-21 14:00 (America/Chicago)
- **When** the rule is saved, then a Supervisor requests the incident one second later, then the audit write is forced to fail for a second rule
- **Then** `access.visibilityrule.created` exists with the rule values, the Supervisor is already refused, and the failed one leaves no rule row

### PEN-32-AC7: Invalid rule refused, existing masks unchanged

- **Given** a visible_only rule naming no role
- **When** it is saved, and separately a user without `work_orders.view_costs` reads a work order
- **Then** the rule answers 422 `visibility_rule_needs_role`, and the work order response omits cost fields exactly as before (existing Run 3 tests pass unamended)

## Open questions

- None open. D14 is an RS item: existing hand-coded masks are not rewritten.

## Resolution (Run 9 R4)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 971dbe3 (QA, before the code; K624 amendment); code 6fe4849 (M097 and the R4 services, screens, QA repairs K624 ext, K639, K640), 2ac452f (X-Client-Operation-Id from the R4 screens, scope names, K641), 68d7aef (GET /visibility-rules/{id}).
- Suites: unit 2211/2211; structural full 1382/1386 then the 4 fixed (slice 653/653, R4 slice 85/85); integration Run9 760/760, R4 set 149/149 and 138/138 after the E2E fixes, Identity|Qualification 211/211, Assets 131/131, Imports 171/171, WorkOrders 419/419, Grants 171/171, Provisioning 30/30, Scheduling|Readiness 33/33, Isolation 1405/1406 then R9-F1 fixed at cause (K639, 11/11 with the document picker); frontend unit 1950/1950; ng build initial 598.32 kB of 600 kB; E2E run9-r4 first pass 1/3 (two product gaps: missing operation ids, scope names; then a missing GET route) then 3/3 three times, route sweep 2/2 (staff 101/109, operator 10/11, 0 errors), run9-r1..r3 + locations-r4 + assets-r4 15/15; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. People, access, external accounts and visibility are RS for Owner (Gate 5: K526-K531, K625-K641). The orchestrator closes after merge.
- This entry: list, detail, audit search and status/reopen answers mask hidden fields (status/reopen masking completes in R4-FIX item R4F-1).
