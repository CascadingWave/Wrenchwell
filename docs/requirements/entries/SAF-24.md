---
id: SAF-24
title: "Permissions: per-site verbs, role templates, protected items"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
pack_tag: "Pack-1"
phase: run12
slice: "F1"
round: "R1"
status: Resolved
source: "F1 file row SAF-24 (F1-B); CG-G1, CG-G16; grounding G1 (SAF-24), G5 section 0 item 3"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S6", "Run 12 Addendum S22", "Run 12 Addendum S23", "Run 12 Addendum S27", "PLT-16", "PLT-22", "PEN-39"]
owner-overlap: "PLT-16 (per-site permission), AM-14 and PEN-39 (protected flags), SAF-23 (guard), R2 (permit template routes use permits.templates), R6 (retention.acknowledge_floor consumer)"
screens: ["Role templates (admin)"]
components: []
---

# SAF-24 - Permissions: per-site verbs, role templates, protected items

## Requirement

**Permissions.** Separate permissions (per site) to view, draft, approve and retire procedures, to record an inspection, to sign a certification, and to manage permit templates. Import, bulk edit and rules cannot change a procedure, an isolation point, the "lockout required" flag or a permit template's hard-stop flag without the approval path (as AST-11 and PMS-13). Every change is audited with actor type. Extension point: PLT-16, PLT-22.

Priority (F1 file): Must (Pack-1)

Source (F1 file): CORE PLT-16, PLT-22, AST-08, PMS-13; SME:WF

Open question (F1 file): none

## Grounding

Tag: PARTIAL. REUSE: per-action, per-site verbs (PLT-16), existing areas and routes for documents, pack records, certifications and permit templates, the shared protected-attribute guard, the audit actor kind. NET-NEW: the verbs `pack_records.approve`, `permits.templates` and `retention.acknowledge_floor`, role templates from the manifest, and a registry of protected safety items.

- Verbs: `Actions.All = [View, Create, Edit, Approve, Sign, Close, Export, Administer]` `Modules.Access.Contracts/AccessContracts.cs:15`; `Areas.PackRecords` `:122`, verbs `[View, Create, Edit, Sign, Administer]` `:169`; role grants `Modules.Tenancy/TenantProvisioning.cs:36,55,90,103` (others `PackRecords [View]`).
- Technician has no pack record verbs, Planner and Supervisor view only (`TenantProvisioning.cs:36,55,57-69`); pack data cannot grant a verb (G5 s0 item 3).
- Procedures map to documents: view `documents.view`, draft `documents.create/edit`, approve `documents.approve`, retire `documents.administer` (`PermitsDocumentsHoldsR5Endpoints.cs:67-83,126`); sign a certification `POST /certifications` `.Requires(PR, Actions.Sign)` `SigningR3Endpoints.cs:87-91`.
- Permit templates: `checklists.administer` `.OnAllSites()` `Api/Endpoints/ChecklistEndpoints.cs:51-63`, versions `PermitsDocumentsHoldsR5Endpoints.cs:25-38`.
- Protected items: `ProtectedAttributeGuard` (`SharedKernel/ProtectedAttributeGuard.cs:9-31`), uses `Assets/AssetService.cs:331,364,388`, `AttributeValues.cs:79`, permit hard-stop `Work/WorkOrderTemplateService.cs:188-190` (`PermitR5Events.HardStopChanged :205`); rule actions cannot set protected fields `Automation/AutomationEvaluator.cs:344-348`.
- Actor kind on audit rows `AuditWriter.cs:117`, import is `source import_batch` (M005 generated:30). No import template targets documents or pack records (`IImportTemplate`).

SAF findings:
- SAF-24a: F1 asks for separate permissions to view, draft, approve and retire procedures; there is no procedure area; procedures use `documents`, and `pack_records` has no `approve` verb.
- SAF-24b: F1 says permit template management per site; the route is `.OnAllSites()` (administrator wide).
- SAF-24c: "import cannot change a procedure" holds by absence of an import template, not by a guard.
- SAF-24d (this writer): ruling S22 names `permits.templates` and `retention.acknowledge_floor`; no `permits` or `retention` permission area exists, and the verb words `templates` and `acknowledge_floor` are not in `platform.permission_action_check` (`M031_PermissionVerbs.sql:8-9`).

## Design

- Verbs (ruling S22): (1) `pack_records.approve`: the word `approve` is a legal verb, so no CHECK widening; add to `AreaActions.Own[pack_records]` and `system-seed.json area_actions` (the five places of conventions section 5); it gates layout statuses marked `requires_verb: approve` (for example a reviewer transition). (2) `permits.templates` and (3) `retention.acknowledge_floor`: both are new verb words and new single-verb areas (`permits`, `retention`); one migration (number assigned at build) widens `platform.permission_action_check` with the two words so R2 and R6 do not each add one; R2 wires per-site template routes to `permits.templates` (replacing `.OnAllSites()` for the Safety variant) and R6 wires the floor acknowledgment; both are in `sensitive_actions`. Existing roles get no new grant (Administrator receives them through `TenantBaselineUpgrades`).
- Role templates (manifest key `role_templates`, SAF-14): `{code, label, family, grants[{area, verb}], per_site true}`; shipped structure: Safety Coordinator, Entry Supervisor, Authorized Employee, Truck Operator evaluator (R1 ships the first and third; the others are added by R2 and R4 content files). Instantiation by an administrator: `POST /role-templates/{code}/instances` (`roles.administer`, body user id, site id, reason) creates a role named from the template and assigned to the person at that site only (existing role and assignment tables), with an additive nullable `template_code` on the role row (name of the table per the Access module at build). Baseline roles are unchanged.
- Technician access (conservative): Technician gets lockout-entry and incident-report verbs only through an Authorized Employee instance granted to a person. Because `pack_records` verbs are area wide, a record type may carry `restrict_to_templates: [codes]` in its layout: create and entry calls then also require that the caller holds a role instantiated from one of those templates (403 `template_required`). The "Authorized Employee" template grants `pack_records.view`, `create`, `edit` restricted to the types that list it.
- Procedure permissions by site (PLT-16 evaluation, not `OnAllSites`): view `documents.view`, draft `documents.create/edit` and `pack_records.create/edit`, approve `documents.approve`, retire `documents.administer`, record an inspection `pack_records.create` (R3), sign a certification `pack_records.sign` or `certifications` route as built, manage permit templates `permits.templates` (R2).
- Protected items: a registry `ProtectedSafetyItems` (data from `flag_definitions` with `protected: true` plus code constants): the `lockout_required`, `authorized_repair_only`, `process_critical` flags, procedure and isolation point writes, and the permit template `hard_stop` flag. All pass `RegulatedActorGuard` or `ProtectedAttributeGuard` (SAF-23): imports, bulk edit and rules are refused by name; the "approval path" for these is the person-only action itself (no separate second approver, a conservative reading of "as AST-11 and PMS-13").
- Audit: every change with actor type: existing events carry `actor_kind`; new `access.roletemplate.instantiated`; refusals `records.regulatedaction.refused`. Screen: Role templates (`admin/access/role-templates`, list of templates and instances, action Instantiate; `roles.administer`). Retention: audit only. RS: roles, audit, isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: view, draft, approve and retire must be separable per site; the person who writes must not be the person who approves.
- Priya Nair [SME]: giving a technician a verb through a template tied to a site and a person is traceable; giving the baseline Technician role the verbs is not.

## Acceptance

### SAF-24-AC1: separate per-site verbs (source acceptance)
- **Given** Alpha with user Marcus Webb holding `documents.create` and `documents.edit` at Plant 1 only, Dana Whitfield holding `documents.approve` at Plant 1 and Plant 2, and Eva Park holding `documents.view` at Plant 2 only
- **When** Marcus drafts a procedure at Plant 1, Dana approves it, Eva opens it, and Marcus drafts one at Plant 2
- **Then** the draft at Plant 1 is 201, the approval 200, Eva's read of the Plant 1 procedure 404 (outside her sites), and Marcus's draft at Plant 2 403

### SAF-24-AC2: import, bulk edit and rule cannot change protected items (negative)
- **Given** a bulk edit of 20 assets setting `lockout_required`, an import row editing an isolation point of a locked header, and a rule `set_field` on a procedure
- **When** each runs
- **Then** all are refused by name (`protected_attribute_person_only`, `regulated_action_person_only`, `denied_regulated`), nothing is written, and each refusal is audited with actor type and source

### SAF-24-AC3: new verbs exist and are enforced
- **Given** the migrated permission catalog
- **When** a user without `pack_records.approve` posts a status change to a status marked `requires_verb: approve`, and the catalog is read
- **Then** the post is 403 and the catalog lists `pack_records.approve`, `permits.templates` and `retention.acknowledge_floor` as sensitive verbs; Administrator holds all three after `TenantBaselineUpgrades`, no other baseline role does

### SAF-24-AC4: role template gives a technician only what is named
- **Given** the template "Authorized Employee" and technician Luis Ortega (baseline Technician: no `pack_records` verbs)
- **When** Dana instantiates the template for Luis at Plant 1 with reason "Authorized on LOTO-PRESS-3 on 2027-03-15"
- **Then** Luis can create entries on record types that list the template at Plant 1 and gets 403 `template_required` on other pack record types and 404 at Plant 2; `access.roletemplate.instantiated` is audited

### SAF-24-AC5: tenant isolation with negative control
- **Given** Alpha's role instances and a Bravo administrator
- **When** Bravo lists role templates and instances and instantiates a template for an Alpha user id
- **Then** Bravo sees only its own instances and the instantiation is 404 for the foreign user; NC1 (Alpha administrator lists, sees Luis's instance) and NC2 (Alpha administrator instantiates, 201)

### SAF-24-AC6: audit in the same transaction
- **Given** an instantiation with a forced audit failure
- **When** it runs
- **Then** no role or assignment row persists; on success the audit row names template, person, site and reason

## Deferred

- Per-site permit template routes and the floor acknowledgment screens use `permits.templates` and `retention.acknowledge_floor`: R2 and R6; this round adds the verbs and the CHECK widening only.

## Resolution (Run 12 R1)

- Evidence (commits on feature/20261116-wrenchwell-run12): schema 4ec39949 (M113-M117), red tests by the QA Engineer subagent before the code 7eff7288 (R1b), 0fc6d563 (R1c), 51a0d8e8 (R1d), 035c8ec8 (R1f), 3b52f37b and d2afaa4d (R1g, R1h); code 6a675bf9 (R1b loader and notices), 9df0a2a2 (R1c guard, links, entries, lock, role templates), fcb3c16a (R1d procedures, M118), d850c5ec (R1e screens), 4b5a61ee (R1f layout views), 86a5a7b2 and the R1h fix (R1g, R1h); E2E 8ef8c6b7.
- Suites: backend unit 2381/2381; integration INT/Run12 191/191 plus siblings (records, signing, documents, qualifications, review tasks, permissions, packs, visibility) green; structural Run12 R1b-R1f and the guarded shards green; frontend 2135/2135; mobile 901 passed; E2E run12-r1 green on the Developer stack (counts in dev_status.md R1).
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. AC3 annotated: no baseline role (Administrator included) holds the new permissions; they come only through role templates (F537, test SAF24_AC3_F537_GivenBaselineRoles). The orchestrator closes after merge.

- Disposition marker: live-auth-owed - the grant ceiling on role template instantiation (fix cluster A) and the template-only permissions are proven by integration tests only; the live E2E instantiated a template as a permitted administrator, not the refused cases.
