---
id: REF-73
title: "Permissions for the pack: area refrigerant, verbs and role templates"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R7"
status: Resolved
source: "F5 file row REF-73; grounding G5 (REF-73); Run 14 Addendum RR27, RR20, RR2"
tag: PARTIAL
decisions: ["RR27", "RR20", "RR2", "PLT-16", "PLT-17", "FL34 (Fleet area pattern)", "D6"]
owner-overlap: "REF-35 (approve clock migration, R3), REF-36 (decide corrected start, R4), REF-48 (release, R5), REF-53/57 (authorized official, R5), REF-69 (accept history), REF-08 (protected attributes), role templates (Run 13 R1)"
screens: ["Roles and templates (existing admin)", "Menu guards"]
components: ["system-seed.json permission_areas and area_actions", "AccessContracts Areas and AreaActions and Actions", "TenantProvisioning AllAreas, UpgradeAreas, Technician Definitions", "refrigerant.pack.json role_templates, class action_verbs, signature slot signer_role"]
---

# REF-73 - Permissions for the pack: area refrigerant, verbs and role templates

## Requirement

Separate permissions (PLT-16): post a transaction; correct a transaction; set rule set or covered status; edit full charge or category; edit pack content; approve a clock migration (REF-35); decide a corrected start record (REF-36); sign as authorized company official; record a release from the inspection schedule (REF-48); accept imported history (REF-69). The technician baseline can post transactions and tests. Acceptance: a technician cannot edit the full charge; a planner cannot sign as authorized official.

Priority (F5 file): Should (Pack-1). Source: PLT-16; PLT-17; SME:PN, WF. Open question: none. Ruling for Scott (RR27): the new area and the additive verbs.

## Grounding

Tag: PARTIAL. Area, role templates, class `action_verbs` and slot signer role are reused; four additive verbs and the finalized mapping are new.

- Fleet pattern: area `fleet` view/create/edit/approve/administer (`AccessContracts.cs:134-136, 222`); baseline grants only Administrator and Auditor (`TenantProvisioning.cs:92,105`); role templates with `per_site`, `site_pack_required` (`fleet.pack.json:465-510`); class `pack_config.action_verbs` maps an action to `area.verb` (`ClassPackConfigContracts.cs:39,140`; `ClassPackRules.cs:190`); template-only permissions (`AccessContracts.cs:154-170`); grant ceiling `GrantCeiling.cs:46-79`; separation of duties via `signature_slot_rule` (`Run9R3.cs:28-52`: signer_role, excluded_sets). Technician baseline holds calculations view/create but no pack_records (`TenantProvisioning.cs:60-68`). Where the area and its seed places are listed: seed (`system-seed.json` ~:36, ~:57), `AccessContracts` Areas and AreaActions, `TenantProvisioning` AllAreas (:92) and UpgradeAreas (:105).
- F5-REF-73-1: the verb list is closed (`Actions`, `AccessContracts.cs:6-42`); the addendum (RR27) extends it additively. G5 had proposed no new verbs (view, create, edit, approve, sign, administer, correct); this entry follows the addendum: four additive verbs `accept_history`, `decide_start`, `release_schedule`, `approve_migration`. If a database CHECK or lookup closes verbs, additive migration M283; G5's reading of the Fleet precedent says none exists.
- F5-REF-73-2: Technician baseline gets `refrigerant.view` and `refrigerant.create` (Definitions plus UpgradeAreas backfill for existing tenants), nothing else (Fleet chose template-only for drivers, DR-8; Operator and Driver get nothing).
- F5-REF-73-3: planner cannot sign as authorized official: RR20 enforces the template's slot signers ON THE SIGNING PATH (additive in R5); here the role template `refrigerant_authorized_official` and the slot `signer_role` are content, and a matrix test proves a planner with `pack_records.sign` is refused.
- K7 (CS13-20) is already on main: role templates count a pack on at a site by `PackSwitchService` effective state (`RoleTemplates.cs:124-125` comment "Run 13 Gate 4 (CS13-20)"); FX14-4 pins it.

## Design

- Area `refrigerant`; verbs and mapping as in the spec section 5.4: `view`; `create` (post a transaction, record a test); `correct` (correct a transaction); `edit` (full charge, category via class `action_verbs`); `administer` (rule set, covered status via class `action_verbs`); `sign` (authorized company official); `approve_migration`; `decide_start`; `release_schedule`; `accept_history`; `import`. Pack content stays `configuration.edit`.
- Role templates (content, `per_site: true`, `site_pack_required: true`): `refrigerant_technician_poster`, `refrigerant_compliance_manager`, `refrigerant_authorized_official`, `refrigerant_importer_approver`, `refrigerant_config_admin`. A role template cannot exceed the grant ceiling; instantiating at a site where the pack is off is refused (CS13-20 behavior).
- Separation of duties kept as built: the proposer of a clock migration cannot decide it (R3 check), the signer slot excludes the preparer (RR20), the person who set a protected attribute cannot approve the pack setting change (existing second-person rule for settings).
- Baseline: Administrator gets all `refrigerant` verbs except `sign` and the four additive decision verbs (they are template-only like `pack_records.approve`); Auditor gets view only; Technician view and create; Planner and Operator none.
- Audit: instantiation `RoleTemplateEvents.Instantiated` as built; refusals audited by the guards. Tests: permission matrix like Run 13 R1, no migration unless M283 is needed. RS: roles (the whole entry is RS roles), isolation by site.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Compliance manager [SME:WF, INF]: separate who can post from who can change the thing the numbers rest on; a technician should never be able to quietly raise a full charge to make a rate pass.
- Planner [SME:PN, INF]: I schedule and see everything but I must not sign the company's name.

## Acceptance

### REF-73-AC1: a technician cannot edit the full charge (source acceptance)
- **Given** Maria Ortega on the Technician baseline at Plant 1 and appliance RTU-4 with full charge 120.000 lb
- **When** she posts an addition (201) and then tries `PATCH` of `ref_full_charge` to 200.000
- **Then** the addition succeeds (`refrigerant.create`), the attribute edit is 403 (`refrigerant.edit` missing), the value stays 120.000, and no history row is written

### REF-73-AC2: a planner cannot sign as authorized official (source acceptance)
- **Given** Hannah Pruitt (planner) holding `pack_records.sign` at Plant 1 and a plan record whose slot requires `signer_role: authorized_company_official`
- **When** she signs as the official
- **Then** the signing path refuses (403) and writes the refusal; Priya Nair, instantiated from `refrigerant_authorized_official` at Plant 1, signs successfully (positive control)

### REF-73-AC3: matrix of the ten permissions
- **Given** the five templates, the Technician baseline, Operator, Auditor and Administrator
- **When** the matrix test calls each of the ten F5 actions as each role
- **Then** only the mapped verb allows each action: post/test `create`; correct `correct`; rule set and covered `administer`; full charge and category `edit`; content `configuration.edit`; migration `approve_migration`; start decision `decide_start`; official `sign` with slot; release `release_schedule`; accept `accept_history`; all others 403

### REF-73-AC4: existing tenant backfill
- **Given** a tenant provisioned before this round with Technicians and an Administrator
- **When** the upgrade runs twice
- **Then** Technicians gain `refrigerant.view` and `refrigerant.create` once (idempotent, no duplicate grant rows), Administrator gains its set, no Operator or Driver gains anything, and the upgrade is audited

### REF-73-AC5: template at a site with the pack off, and the ceiling (negative)
- **Given** Plant 2 with the pack switched off at the site and organization on, and an administrator whose own grants lack `refrigerant.decide_start`
- **When** the administrator instantiates `refrigerant_compliance_manager` at Plant 2 for Dev, and separately tries to grant `decide_start` to a role
- **Then** the instantiation is refused (pack off at the site) and the grant above the ceiling is refused with the existing ceiling message

### REF-73-AC6: isolation, concurrency and replay
- **Given** a Bravo administrator, Alpha's template instances, and two administrators instantiating the same template for the same user at the same site at the same time
- **When** the Bravo administrator reads Alpha's role instances, and both Alpha requests are sent (one replayed five times with one operation id)
- **Then** Bravo gets 404, exactly one instance exists (the second request gets 409), the replay returns the first body, and NC1 (Alpha admin reads, 200) and NC2 (Alpha admin instantiates once, 201)

## Deferred

A custom per-customer permission editor beyond the existing roles screen; separate permission for pack content approval beyond `configuration.edit` (not asked by the F5 file). The ten permissions' wording in the UI is labelled starter for counsel.
