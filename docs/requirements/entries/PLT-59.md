---
id: PLT-59
title: "Automation permission, site scope and audit"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-59; W/grounding_B2.md section 3 PLT-59"
parent: "PLT-59 (Module J). Round R7."
decisions: ["Addendum D24", "Addendum D14"]
owner-overlap: "PLT-16 custom roles, PLT-55 (rule form), PLT-60 (actor)"
screens: ["scr-aut-rule-list", "scr-aut-rule-form"]
components: []
---

# PLT-59 - Automation permission, site scope and audit

## Requirement

Full source text: "Creating, changing and enabling rules requires its own permission, scoped by site; each change is audited".

Screens: scr-aut-rule-list, scr-aut-rule-form. Permission area automation, verbs automation.view, automation.create, automation.edit, automation.enable, automation.administer. Baseline: Administrator holds all; no other baseline role holds any (Addendum D24). RS (roles).

REUSE: the four-place permission declaration (Areas constants in Access.Contracts AccessContracts.cs, system-seed.json permission_areas and area_actions, Tenancy TenantProvisioning AllAreas and Definitions, UpgradeAreas backfill), SQL CHECK widened by a new migration (M031_PermissionVerbs.sql pattern), `.Requires(Areas.X, Actions.Y)` endpoint metadata test, site scope lists [V grounding_A section 5]. NET-NEW: the automation area and its five verbs in all four places plus the CHECK widening, site scope on rules.

Decision: author and enabler are separate verbs (automation.create / automation.edit versus automation.enable). A site-scoped rule acts only on its sites; an organization-wide rule needs the verb at all sites. A rule keeps running when its author loses the role or is deactivated (it runs as the system actor, PLT-60); the owner column then shows "former user". Out-of-site rules answer 404. Audit events on every change: `automation.rule.created`, `automation.rule.edited`, `automation.rule.enabled`, `automation.rule.disabled`, `automation.rule.retired` with who, when, before and after.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya [SME]: separating write from enable stops a single account from silently changing live behavior [V Module J].
- Edge cases [INF]: backfill for existing organizations gives the new area to Administrator only; custom roles can be granted the verbs.

## Acceptance

### PLT-59-AC1: Site-scoped editor limited to own site (negative)

- **Given** an editor with automation.edit at Site A only
- **When** they open or change a Site B rule
- **Then** the answer is 404 and nothing changes

### PLT-59-AC2: Enabling is audited

- **Given** a user with automation.enable
- **When** they enable a rule
- **Then** `automation.rule.enabled` records who, when, old and new state

### PLT-59-AC3: Author loses access

- **Given** a rule created by a user whose role is then removed
- **When** the next event arrives
- **Then** the rule still runs and the owner shows "former user"

### PLT-59-AC4: Verbs in all four places

- **Given** the build
- **When** the structural permission tests run
- **Then** each automation verb exists in the registry, the seed, provisioning and the upgrade path, and each endpoint declares its requirement

### PLT-59-AC5: Tenant isolation

- **Given** organizations A and B
- **When** a B Administrator requests an A rule
- **Then** the answer is 404

## Out of scope here

Approval of rule changes by a second person (later).

## Open questions

- None.

## Test notes

backend: permission matrix. api: 403/404. structural: area declared in four places, SQL CHECK includes verbs.

## Resolution (Run 4)

- Evidence: Run 4 round R7 (R7a backend, R7b frontend; the R7 commit) on branch feature/20261104-wrenchwell-run4. Permission area automation (view, create, edit, enable, administer) in all four places, Administrator only by default and Auditor view; site-scoped editors limited to their sites (404 elsewhere); an org-wide rule needs the all-sites grant; enabling audited automation.rule.enabled; the enabler's tenant/sites/verbs snapshot bounds the rule (K137). Tests: AutomationRuleTests, Run4RoundR7Tests.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-B8: notify recipients for inspection and PM-cycle subjects are checked with scheduling.view. G4-B9/C7: pause and resume need automation.administer on all sites. Tests: Gate4Stream2Tests.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
