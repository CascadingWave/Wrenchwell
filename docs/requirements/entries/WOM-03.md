---
id: WOM-03
title: "Work order types and closeout levels"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-03; docs/requirements/modules/cmms-business-requirements.md line 49; BR D1 (approved 2026-10-30); PR03 PD16"
parent: "WOM-03 (Module A). Evidence SME:MD, RT, AR, WF; RES 9; PR03 8.6, 3.1."
decisions: ["BR D1", "BR D2", "Addendum D1", "Addendum D10"]
owner-overlap: "WOM-13 checklists, WOM-20 failure data, WOM-28 verification, WOM-40 required-by-type fields, MOB-24 fast closeout consume the type and level"
screens: ["scr-wom-type-list", "scr-wom-add", "scr-wom-detail"]
components: []
---

# WOM-03 - Work order types and closeout levels

## Requirement

Full source text: "Work order types are admin-defined. Starting set: routine PM, corrective, inspection, project, safety-critical. The type decides which fields are required at start and at closeout. **Four closeout levels (D1, approved):** routine (minimal); breakdown (what failed, what was done); safety-critical (adds checklist and signature); regulated inspection (adds date, inspector signature, equipment identifier, description, and actual readings as numbers with units, driven by the checklist step types). **Routine closeout target: 3 taps (accepted by the Orchestrator 2026-10-31, PR03); the tap and entry targets for each level are to be set with a practitioner.** Safety precedence among the safety concepts is in A9."

Screens: scr-wom-type-list (admin list and edit of types, each mapped to a closeout level), used by scr-wom-add. Permission area: work_orders (administer for the type list).

REUSE: the admin list mechanism `app.config_list` (kind `type`) and `config_list_value` (Code, Label, MeaningFlags, Active, SystemDefined) with seeds in Modules.Config/Seed/baseline-config.json [V grounding_A section 1]; NET-NEW: the WO type seed list, the type-to-closeout-level mapping and the required-fields-by-type data.

Decision: types and closeout levels are two separate concepts (types: routine PM, corrective, inspection, project, safety-critical; levels: routine, breakdown, safety-critical, regulated inspection). The admin maps each type to a level; "corrective" maps to breakdown and "inspection" to regulated inspection only by default. Screens never say bare "routine"; they say "type routine PM", "closeout level routine" or "priority Routine" [V grounding_B1 section 4]. Decision: changing a type after work started never lowers the closeout level silently; it needs a permitted role, a reason and an audit event (Walter Fontaine lens). RS: the override touches audit and roles.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: a type change after start must not lower the level; require a logged override [V grounding_B1].
- Rosalie Thibodeaux [SME]: the level routine keeps the path near 3 taps; routine closeout asks for no failure coding (PD2) [V].
- Marcus Delacroix [SME]: required-by-type fields belong at closeout, not at creation, so the phone create form stays short [INF].
- The tap and entry targets per level are [U]: to be set with a practitioner; 3 taps is the working default only.
- The pack record-type registry (PEN-13) may later add types; the type list is data, not code [INF].

## Acceptance

### WOM-03-AC1: Admin defines a type and level

- **Given** an administrator on scr-wom-type-list
- **When** they add type "corrective" mapped to closeout level breakdown and save
- **Then** the type is offered on scr-wom-add, the level is stored with it, and one audit event `workorders.type.created` is written

### WOM-03-AC2: Level drives required closeout fields

- **Given** orders of a type at level routine and of a type at level breakdown
- **When** each is completed
- **Then** the routine order asks for no failure coding and the breakdown order requires what failed and what was done, and the screen names the missing field instead of a disabled button

### WOM-03-AC3: Lowering the level is refused without override (negative)

- **Given** an In progress order of type safety-critical
- **When** a user without the override permission changes its type to routine PM, and then a permitted user does so without a reason
- **Then** the first is refused with 403 and the second is refused with an inline reason error; with a reason the change saves, the level is kept at the higher one until the override is recorded, and `workorders.workorder.type_overridden` carries who and why

### WOM-03-AC4: Retired type keeps history and tenant isolation

- **Given** a type retired by the administrator and an organization B administrator
- **When** an old order of that type is opened, and B requests A's type list
- **Then** the old order still shows the type, new orders cannot choose it, and B gets only B's own types (A's ids answer 404)

### WOM-03-AC5: Phone closeout path

- **Given** a technician on a 320 px phone with an order at closeout level routine
- **When** they complete it
- **Then** only the fields the level requires are shown, in one column, and no failure fields appear

## Out of scope here

The tap counts per level (MOB-24); failure data (WOM-20); signature levels (WOM-51); verification (WOM-28).

## Open questions

- Tap and entry targets per level: to be set with a practitioner (source). 3 taps is measured, not claimed as validated.

## Test notes

backend: type-to-level mapping, override rule. api: permissions and 404 across organizations. e2e: admin type list, closeout fields per level, @phone.
