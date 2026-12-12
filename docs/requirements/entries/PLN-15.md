---
id: PLN-15
title: "Crafts and skills"
module: "Planning (PLN)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/s3_rows.md row PLN-15; W/grounding_B2.md section 1 PLN-15; Module B PLN-15"
parent: "PLN-15 (Module B). Round R6."
decisions: ["Addendum D16", "Addendum D24"]
owner-overlap: "PLN-03 (capacity by craft), WOM-11 (qualification warning, kept separate), D5 (no auto-assignment)"
screens: ["scr-pln-availability"]
components: []
---

# PLN-15 - Crafts and skills

## Requirement

Full source text: "Crafts and skills: a list of crafts and skills on each person, used for capacity by craft (PLN-03), qualification warnings (WOM-11) and later auto-assignment (D5)".

Screen: scr-pln-availability (crafts shown and edited beside working hours). Permission area: scheduling (scheduling.availability to edit a person's crafts; scheduling.view to see).

REUSE: qualification types and qualifications (app.qualification_type, app.qualification, with `required_qualification_type_ids` on work order types and templates) [V grounding_A section 4]. NET-NEW: the craft tag on a person (a primary flag, several crafts counted once) and the capacity-by-craft roll-up. Addendum D16 says crafts reuse qualifications; the B2 proposal for a separate `craft` admin list and a `people.edit_crafts` permission is therefore NOT adopted (flagged conflict, registry wins; verb is scheduling.availability).

Decision: a skill is not a WOM-11 qualification and the two are not merged. A retired craft is not offered, history stays. There is no "assign best match" (D5). Edits are audited under the availability events (`scheduling.availability.edited`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: capacity by craft only works if a person with two crafts is counted once [V grounding_B2].
- Edge cases [INF]: an order requiring a craft assigned to someone without it warns but saves; the primary craft decides default roll-up.

## Acceptance

### PLN-15-AC1: Several crafts counted once

- **Given** Ana with Electrician (primary) and Millwright
- **When** capacity by craft is shown for a day
- **Then** her hours are counted once, under Electrician

### PLN-15-AC2: Required craft warning

- **Given** an order that requires an Electrician
- **When** it is assigned to a person without that craft
- **Then** a warning shows and the save succeeds

### PLN-15-AC3: Retired craft

- **Given** a craft is retired
- **When** a Planner opens the craft picker and an old person record
- **Then** the retired craft is not offered and the old record still shows it

### PLN-15-AC4: Permission and isolation (negative)

- **Given** a user without scheduling.availability and a user from another organization
- **When** each tries to edit crafts or read another organization's person crafts
- **Then** the first gets 403 and the second 404; nothing is written

## Out of scope here

Skill levels; auto-assignment (D5).

## Open questions

- Whether skills and crafts share one list: lean one list with a type flag.

## Test notes

backend: capacity roll-up counts once. api: 403/404. e2e: craft edit.

## Resolution (Run 4)

- Evidence: Run 4 round R6b (backend, frontend; the R6b commit) on branch feature/20261104-wrenchwell-run4. Crafts through qualifications (ruling R-P4): a person's primary craft (qualification.is_primary, M054) counts their hours once in capacity by craft; the required-craft (qualification) warning shows in the schedule preview and the save succeeds with warning codes on the assignment; retired qualification types are not offered but old records still show them; crafts editing under scheduling.availability (audited scheduling.availability.edited); isolation. Tests: CraftsDigestsGapsTests (PLN15_*); vitest pln-r6b.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-C6: per-person craft routes answer 404 unless the person holds a grant at one of the caller's scheduling.availability sites. Tests: Gate4Stream3Tests.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).
