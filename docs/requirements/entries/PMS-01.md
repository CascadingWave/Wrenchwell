---
id: PMS-01
title: "PM definition"
module: "Preventive maintenance (PMS)"
priority: Must
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-01 and Q1, Q2, Q14; grounding_A.md sections 1, 4, 5; Addendum Run 4 D1, D2, D3, D6, D24"
parent: "PMS-01 (Module B). Round R2. Includes the PM link from work orders (WOM-07-LINK is not a separate entry)."
decisions: ["Addendum D1", "Addendum D2", "Addendum D3", "Addendum D6", "Addendum D24", "PD1", "DI4"]
owner-overlap: "PMS-02 calendar trigger, PMS-03 hard maximum, PMS-13 change control, PMS-09 targets, PMS-10 generation (R3), WOM-07 planned flag and pm_schedule_id, WOM-13/14 checklist templates"
screens: ["scr-pm-list", "scr-pm-form", "scr-pm-detail"]
components: []
---

# PMS-01 - PM definition

## Requirement

Full source text: "A PM defines: name; one or more assets, or an asset class; trigger or triggers; checklist or template; work order type and priority; estimated hours; parts; assignee or group; lead time; active dates or seasonal window; pinned procedure revision. Regulated PMs (PR03 3.5): a regulated flag, a hard maximum interval (PMS-03), a source citation and an effective date for the interval. Tag, criticality and class are effective-dated, and each PM work order records the identifier values in force at the time (PR03 4.6). The regulated flag, hard maximum and source are protected attributes: CSV import (PMS-18), class-wide edits (PMS-09) and bulk edits change them only through the PMS-13 approval; AI never sets or changes them (PR03 7.9); every write records the actor type (human, import, API, rule, AI) (PR03 7.5)."

Screens: scr-pm-list (filters site, class, regulated, status, next due), scr-pm-form (definition, triggers, targets, job plan pin, regulated attributes), scr-pm-detail (instances, cycles, versions, next due). Edits to existing screens: work order detail gets a "PM origin" chip linking to the PM schedule; asset detail gets a PM tab. Permission area: scheduling (scheduling.view, scheduling.create, scheduling.edit, scheduling.administer; scheduling.approve for protected attributes under PMS-13). Technician has view of own orders only.

REUSE (confirmed paths): work order source `pm`, `generated`, `pm_schedule_id` (no FK yet) in `backend/src/Wrenchwell.Data/Migrations/Sql/M030_WorkOrderCore.sql`; `WorkOrderService.CreateFromAsync` in `backend/src/Wrenchwell.Modules.Work/WorkOrderCreation.cs` (reached through a NEW interface, D2); work order types `routine_pm` and `project`, checklist templates and work order templates (`WorkOrderTemplateService.cs`); assets, classes, hierarchy (`backend/src/Wrenchwell.Modules.Assets`); `PlanningSeams.EffectivePlanned` forces planned work for generated orders (`backend/src/Wrenchwell.Modules.Work.Contracts/ListContracts.cs`). NET-NEW: tables pm_schedule (+version, change_proposal), pm_trigger, pm_instance (one per target asset), pm_cycle, pm_part_line; the job plan reference (template version pin, D1); `IWorkOrderGenerator` in Work.Contracts (D2); a real FK from work_order to pm_schedule and an immutable `pm_cycle_id` (D3, new migration, applied files stay frozen); a PM numbering sequence; permission area scheduling in four places (Areas, system-seed.json, TenantProvisioning, UpgradeAreas, plus SQL CHECK widening); retention record types (D25); the three screens and the origin chip; PM schedule state table below.

State table, PM schedule (Draft > Active <> Suspended > Retired): Draft to Active (scheduling.edit; guard: at least one trigger, one target, a job plan pin; regulated needs hard maximum, citation and effective date), Active to Suspended and back (scheduling.suspend, PMS-14), Active or Suspended to Retired (scheduling.administer, guard PMS-14 open-order decision; regulated retire via PMS-13 approval). Timers: generation lead time (R3), hard-max warning (PMS-03). Events: `scheduling.pmschedule.created`, `.edited`, `.activated`, `.suspended`, `.resumed`, `.retired`, `.version_proposed`, `.version_approved`, `.version_rejected`; `scheduling.pmtrigger.added`, `.edited`, `.removed`; `scheduling.pminstance.created`.

Decision (D1): a PM schedule is the definition; the job plan is a reference to the existing checklist template version and work order template with a pinned revision; one schedule instance exists per target asset, so a one-asset PM is a PM with one target. Class targets resolve at generation. The generator supplies type routine_pm, priority, location, title, assets, checklist, source pm, generated true (D2); the order starts Draft or Approved per the PM's `auto_approve` setting, default following the type's approval rule; the system actor never approves. Parts are text lines on the job plan copied at generation (parts reservation is Run 5).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: fixed calendar by default, lead time per PM, assignee a group or queue, never an auto-assigned person (D5) [V grounding_B1 section 0].
- Walter Fontaine [SME]: regulated flag, hard maximum and source are protected attributes; change is an approved, versioned proposal, never a quiet edit [V].
- Raymond Guidry [SME]: the PM list answers "what is due and what is regulated" in one screen [INF].
- Tag, criticality and class effective dating belongs to Assets (AST); whether it exists is [U]; the generated order records the values in force at generation as a snapshot [INF].
- No compliance claim: a regulated flag is a record-keeping aid, not certification of any authority's requirement.
- Roles/audit/tenant isolation/retention: RS. pm_schedule is retained while any order references it, never purged (D25); no user delete action.

## Acceptance

### PMS-01-AC1: Save needs a trigger and a target (negative)

- **Given** a user with scheduling.create at Site A
- **When** they save a PM with no trigger, or with no asset and no class, or with no job plan pin, or with a name already used by an active PM at that site
- **Then** each save is refused with an inline error on the named field, nothing is stored, and no audit event is written

### PMS-01-AC2: Regulated PM needs its three attributes

- **Given** the regulated flag on
- **When** the user saves without a hard maximum, citation or effective date, and then with all three on a fixed calendar trigger
- **Then** the first is refused naming the missing attributes (a floating regulated trigger is refused too, PMS-02), and the second saves as version 1 with `scheduling.pmschedule.created` carrying the actor type human

### PMS-01-AC3: Protected attribute change becomes a proposal

- **Given** an Active regulated PM and an editor with scheduling.edit
- **When** the editor changes the hard maximum directly, or an API call with actor type ai tries to set the regulated flag
- **Then** the change is not applied, a change proposal is created for the human case (PMS-13), the AI attempt is refused and audited, and the old values stay in force

### PMS-01-AC4: Class target resolves at generation

- **Given** a PM targeting an asset class with 12 assets and an asset added to the class next week
- **When** the next generation sweep runs
- **Then** the new asset has its own schedule instance created (`scheduling.pminstance.created`), the PM itself shows no edit event, and an asset moved out of the class stops generating without touching the others

### PMS-01-AC5: Generated order records the PM and the identifiers in force

- **Given** a generated order whose asset tag is renamed afterwards
- **When** the order and the PM detail are opened
- **Then** the order shows the tag in force at generation, the PM origin chip links to the PM schedule and cycle, the order cannot be changed to unplanned, and its pm_cycle_id cannot be altered

### PMS-01-AC6: Permission, site and tenant isolation (negative)

- **Given** a Technician (scheduling.view, own orders only), a Planner at Site A only, and a user of organization B
- **When** the Technician posts a new PM, the Planner opens a PM targeting only Site B assets, and the B user requests A's PM id
- **Then** the Technician gets 403, the Planner and the B user get 404 with no hint, and nothing is stored

### PMS-01-AC7: Phone layout of the list

- **Given** the PM list on a 320 px screen
- **When** a Planner filters by regulated
- **Then** rows show name, next due with the site zone label and status chip without horizontal scroll, and the one main action stays top right

## Out of scope here

Generation and lead time behaviour (PMS-10, R3); triggers beyond the form fields (PMS-02, PMS-04, PMS-05); CSV import (PMS-18, R4); parts reservations (Run 5).

## Open questions

- Whether `auto_approve` defaults on for non-regulated types (lean: follow the type's approval rule).
- Effective dating of tag, criticality and class in Assets.

## Test notes

backend: state table transitions, protected attribute gate, isolation class with negative control for every new table, catalog entries, migration lock file. e2e: create a PM, see the origin chip on a generated order. frontend unit: form validation and list filters.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC1, AC2, AC3, AC6 and AC7 (phone list) built and tested in R2 (M047, PmScheduleService, /api/v1/scheduling/pm, scr-pm-list/form/detail; PmScheduleApiTests, PmChangeControlTests, pm-r2b.spec, e2e run4-r2).
- Remaining: AC4 (class target resolved at generation) and AC5 (generated order records the PM and identifiers) need the R3 generator (PMS-10). The entry stays Open until then (fork K31).

## Resolution (Run 4)

- Evidence: Run 4 round R3 (R3a 9368d6b; R3b and the R3 close commit) on branch feature/20261104-wrenchwell-run4. R2 built AC1-AC3, AC6, AC7; R3 adds AC4 (class target resolved at each sweep: joiners get instances, retired assets stop) and AC5 (generated order carries source pm, pm_schedule_id, pm_cycle_id = cycle id, due date, PM number title, asset snapshot, checklist, type and priority; auto-approve only when the type needs no approval). Tests: PmGenerationTests PMS01_AC5 x2, PMS09_AC4.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A2: a PM whose suspend-until date is reached (site-local) is resumed by the sweep through the resume path, as the system actor (scheduling.pmschedule.resumed, rebase cause Resumed). Tests: Gate4Stream1Tests G4A2_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
