---
id: SAF-09
title: "Authorized-repairer check"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-09 (Should, Pack-1); CORE AST-12, WOM-11, D6, PLT-18"
tag: REUSE
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S9", "Run 12 Addendum S7", "Run 12 Addendum S1", "Run 12 Addendum S27", "D6", "PEN-30", "PEN-39", "SFD2 (warn, not block, pattern)"]
owner-overlap: "SAF-35 (same warning mechanism), SAF-61 (designated personnel at return to service), SAF-05 (process-critical flag), PEN-30 qualification requirements, PEN-39 pack flags"
screens: []
components: []
---

# SAF-09 - Authorized-repairer check

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-09 | **Authorized-repairer check.** An asset can carry the flag "authorized-repair only" (AST-12). The qualification "authorized repairer" is recorded per asset class (PLT-18). At assignment the planner sees a **warning** if the assignee lacks it (D6, not a block); the work order shows the warning to the technician; the assignment and any override are logged. | Should (Pack-1) | REG [V] 1910.178(q)(1) ("repairs shall be made by authorized personnel"); 1910.179 adjustments and repairs paragraph (3)(i) ("only by designated personnel"); CORE AST-12, WOM-11, D6; analysis SAF-09 | Is "authorized" set by the employer's own list? yes per the text; the product only holds the list |

## Grounding

Tag: REUSE (G4), with the trigger keyed by asset class in the base build. REUSE: pack flag per asset, protected-attribute guard, the assignment warning with a required reason and audit. NET-NEW (small, data and one ruling-backed extension): the flag definition, the qualification type and requirement rows as pack data, and the requirement subject `asset_flag` so the flag drives the warning (S9).

Evidence:
- Flag storage: `app.asset_pack_flag` (`M008_AssetCore.generated.sql:144`), definition `platform.pack_flag_definition` (`M002:279`).
- Protected: `ProtectedAttributeGuard.EnsurePerson` at `AssetService.cs:331,364`; refusal event `assets.packflag.refused` `:388-390`.
- Requirement lookup joins `asset_class` rows: `QualificationRequirements.cs:~262-272`; assignment warning, 409 `qualification_warning`, reason required: `WorkOrderAssignments.cs:322-340`.
- Scoped matching is stored but not matched today (G4 0.5): `Qualifications.cs:277-299`; S9 (R1) adds scope matching and `asset_flag` subjects.
- Flag definitions have no seeding code: `PackContentMaterializer.cs:43,60,80-85` (S1 adds the key).

SAF findings (G4): F1 the requirement is attached to the asset class, not read from the flag, so the flag is informational until S9. F2 "Operator role" is not relevant to this row.

## Design

Pack data (S1): flag definition `authorized_repair_only` (protected, person-only, never by import, rules or AI, S7); qualification type "Authorized repairer"; `qualification_requirement` rows with `subject_kind = asset_flag` (S9, additive) naming the flag, `enforcement = warn`, `check_at = ['assignment', 'start']`. A site with assets of a class that must always be authorized-only may also add a requirement with `subject_kind = asset_class` (existing). Matching uses the scope fields once S9 lands.

Behavior reused as-is: at assignment the planner receives 409 `qualification_warning`; an acknowledgment reason is required; the work order shows the warning to the technician (existing); nothing blocks (D6).

Audit: the override is logged as `workorders.assignment.warning_acknowledged` (the assignment path stores the acknowledgment today; this names the event, to be confirmed against `docs/audit/event-catalog.md` at build) with user, reason, requirement id; the flag set and clear events and `assets.packflag.refused` already exist. Retention: qualification record type existing. Endpoints: assignment route (existing permission), flag routes (existing `assets` verbs, person only). Screens: none new. Protected attributes: the flag (S7).

RS: roles (person-only flag), audit.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the product holds the employer's list; it must never claim someone is "authorized", only that a record exists.
- Marcus Delacroix [SME]: a warning at planning time is useful; one at start only is too late to move the job.

## Acceptance

### SAF-09-AC1: warning at assignment, then logged override
- **Given** asset PMP-220 flagged `authorized_repair_only` (set by a person on 2027-02-01), a requirement row of subject `asset_flag` with warn, and technician Mireille Landreneau without the "Authorized repairer" qualification
- **When** planner Hugo assigns Mireille to work order WO-5531 on 2027-03-15 and supplies the reason "Only tech on shift, supervisor aware"
- **Then** the first attempt answers 409 `qualification_warning`, the second with the reason succeeds, the work order shows the warning to Mireille, and one `workorders.assignment.warning_acknowledged` row holds user, reason and the requirement

### SAF-09-AC2: no warning for a holder (negative)
- **Given** technician Etienne Babin holds the qualification, effective 2026-11-01 and unexpired
- **When** Hugo assigns Etienne to WO-5532 on PMP-220
- **Then** no warning is returned and no acknowledgment event is written; a holder whose qualification expired 2027-02-28 gets the warning on 2027-03-15

### SAF-09-AC3: flag cannot be set by import or AI (negative)
- **Given** an import row and an AI service account that each try to set `authorized_repair_only` on PMP-221
- **When** they run
- **Then** both are refused, nothing is set, and `assets.packflag.refused` is written with the actor kind; a permitted person succeeds

### SAF-09-AC4: tenant isolation with negative control
- **Given** the flagged asset of Alpha, an Alpha planner whose sites exclude the asset's site, and a Bravo planner
- **When** each assigns a technician to a work order on that asset
- **Then** both get 404 identical to an unknown work order and see no warning text; negative control NC1 is the in-site planner receiving the warning, NC2 is the in-site planner who holds the qualification getting no warning

### SAF-09-AC5: warning is never a block and acknowledgments are idempotent
- **Given** the same assignment sent twice with `X-Client-Operation-Id` 0192f0cc-0900-7000-8000-000000000001
- **When** the request repeats
- **Then** one assignment and one acknowledgment event exist, and the assignment is never refused for the missing qualification

## Deferred

None.

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
