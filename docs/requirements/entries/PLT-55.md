---
id: PLT-55
title: "Automation rule definition and starter templates"
module: "Platform (PLT) - Automation rules (E5)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Business_Requirements/cmms-business-requirements-J-competitive-gap-additions.md J2 PLT-55; W/grounding_B2.md section 3 PLT-55 and Q1"
parent: "PLT-55 (Module J, supersedes WOM-55). Round R7."
decisions: ["Addendum D14", "Addendum D24", "Addendum D27"]
owner-overlap: "PLT-56 (event and action catalog), PLT-57 (run log), PLT-58 (safeguards), PLT-59 (permission), PLT-60 (system actor), PLT-61 (kill switch and config)"
screens: ["scr-aut-rule-list", "scr-aut-rule-form", "scr-aut-rule-test"]
components: []
---

# PLT-55 - Automation rule definition and starter templates

## Requirement

Full source text: "An administrator can define a rule: one trigger, optional conditions, one or more actions, with an on and off switch. A set of 5 to 6 starter rule templates ships (for example overdue by a set number of days, notify the supervisor); the final list comes from a practitioner".

Screens: scr-aut-rule-list (rules, state, last run, template gallery), scr-aut-rule-form (one guided page: When, Only if, Then; not a wizard), scr-aut-rule-test (dry run, see PLT-58). Permission area: automation (automation.view, automation.create, automation.edit, automation.enable, automation.administer). Administrator only by default; technicians never see these screens.

REUSE: audit writer, `INotifier` and notification types, rule data lookup, `config_list` (Modules.Config), per-org job loop (Hosting OrganizationJobs.cs), `escalation_rule` precedent for rule shapes [V grounding_A sections 2, 5; B2 section 0]. NET-NEW: `automation_rule` with immutable `automation_rule_version` (event, AND-only conditions, ordered actions max 3, scope sites, enabled), the template gallery, the guided form (no rule engine, workflow or automation code exists; grounded by search for rule engine, automation, workflow: zero hits), the single event registry file `AutomationEvents`, a lazy route group under Administration, and the Automation menu group.

Decision (Addendum D14): a flat rule = one event from the registry, AND-only conditions on the subject record plus one hop (asset class, site, priority, type) with `field op value` from an allow-list, and ordered actions. Rules save disabled. An edit creates an immutable version; the rule references records by code, not UUID, so export and import work. A rule that references a retired priority or type is flagged "needs attention" and does not run. Starter templates ship disabled; the list of 5 to 6 is a practitioner call [U]. Candidates [SME]: overdue N days notify supervisor; emergency order created notify on-call role; on hold more than N days notify planner; repeat failure within N days create an inspection order; downtime over a threshold notify reliability; major PM finding notify planner.

State table, automation rule (Draft > Tested > Enabled <> Disabled > Retired):

| From | To | Event | Roles | Guard | Timer |
|---|---|---|---|---|---|
| Draft | Tested | dry run completes | automation.edit | rule valid | none |
| Draft or Tested | Enabled | enable | automation.enable | at least one action; tenant kill switch not required to be off to save but nothing runs while on | none |
| Enabled | Disabled | disable | automation.enable | none | none |
| Disabled | Enabled | enable | automation.enable | re-validate references | none |
| Draft, Tested or Disabled | Retired | retire | automation.administer | no run in flight | none |
| Tested | Draft | edit creates a new version | automation.edit | none | none |

Audit: `automation.rule.created`, `automation.rule.edited`, `automation.rule.enabled`, `automation.rule.disabled`, `automation.rule.retired`, `automation.rule.tested`; each carries before and after values and the version.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: a rule that can do anything is a rule nobody trusts; keep the catalog small [V grounding_B2].
- Priya [SME]: rules are configuration with a change log, not code [V Module J].
- Rules never cross tenants; reads and writes stay inside the rule's organization and sites (Addendum D14).
- The final starter list is [U] pending a practitioner.

## Acceptance

### PLT-55-AC1: Template creates a disabled rule

- **Given** an Administrator with automation.create
- **When** they pick "Overdue 2 days, notify supervisor" from the gallery
- **Then** a Draft rule is created disabled with a readable summary sentence, and `automation.rule.created` is audited

### PLT-55-AC2: Rule without an action is refused (negative)

- **Given** a rule form with an event and no action, or a fourth action, or a free-text script
- **When** the user saves
- **Then** validation refuses with an inline error and nothing is saved

### PLT-55-AC3: Edit creates a version

- **Given** an Enabled rule at version 1
- **When** an Administrator edits a condition
- **Then** version 2 is stored, version 1 is unchanged, `automation.rule.edited` records before and after, and the rule returns to Tested until re-enabled

### PLT-55-AC4: Retired reference flagged

- **Given** a rule that names a priority later retired
- **When** the list loads
- **Then** the rule shows "needs attention" and does not run

### PLT-55-AC5: Tenant isolation and site scope

- **Given** organizations A and B, and a rule scoped to Site A
- **When** a B user requests the rule, or a user without Site A edit tries to change it
- **Then** the B user gets 404 and the other user gets 404 (out-of-site)

## Out of scope here

Webhook action (PLT-30 is slice S5; JD2 ruled as no outside call, D27); OR or nested conditions; scripts.

## Open questions

- Final starter template list: practitioner.

## Test notes

backend: validation and version immutability. api: 403/404. frontend: rule form key stable (data-ww-form). e2e: create from template.

## Resolution (Run 4)

- Evidence: Run 4 round R7 (R7a backend, R7b frontend; the R7 commit) on branch feature/20261104-wrenchwell-run4. Rule definition: rules save disabled (state Draft), six starter templates create disabled drafts, a rule needs 1-3 actions (422 otherwise, also enforced in SQL), unknown field/operator/value refused, an edit creates an immutable version (the enabled version keeps running until enabled again), retired references flagged needs attention, site scope and tenant isolation (404). Screens scr-aut-rule-list and scr-aut-rule-form (one guided page). Tests: AutomationRuleTests, R7IsolationTests; vitest aut-r7b; E2E run4-r7.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).
