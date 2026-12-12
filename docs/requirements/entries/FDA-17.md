---
id: FDA-17
title: "Sanitation tasks as PMs, no shipped frequency"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-17 (F2.4); grounding G4 (FDA-17); Addendum PD23; Food decision FD1"
tag: REUSE
decisions: ["FD1", "PD23", "PMS-01 to PMS-03", "PMS-19", "D4"]
owner-overlap: "FDA-16 (keep-running), FDA-18 (sanitation record), FDA-54 report 3 (R8 done against due), FDA-13 (release checklist)"
screens: ["pm/new", "pm/:id", "work-order-types"]
components: ["food.pack.json work order type food_sanitation and shell food.sanitation_record", "PmScheduleSupport (existing regulated rules)", "FoodPackStructureOnlyTests (no interval)"]
---

# FDA-17 - Sanitation tasks as PMs, no shipped frequency

## Requirement

Cleaning and sanitizing of food-contact equipment, non-food-contact equipment and facility areas are PM templates (calendar, meter or event triggers) with checklists. The product sets no frequency: the source says cleaning is done "as frequently as necessary" and the customer decides; the pack ships step structure and citation tags only. A customer may mark a sanitation PM as regulated and enter a hard maximum from its own written procedure, with "customer procedure" as the source citation. Acceptance (F2): a new sanitation PM has no default interval; a hard maximum, if set, shows on the PM with its source text. Priority: Must (Pack-1). Source: 21 CFR 117.35(d), (e), 117.40(c), 117.80(c)(1) as cited in F2; PMS-01 to PMS-03, PMS-19. Open question Q5 (who owns sanitation; whether the crew is a user) stays recorded.

## Grounding

Tag: REUSE. Source: G4 FDA-17, re-verified.

- PM engine: targets asset, class, location and pack flag; calendar, meter and event triggers; a PM needs a trigger the planner types, no default interval (per grounding, `Scheduling.Contracts/PmContracts.cs:25-42`).
- A regulated PM needs the source citation, the effective date and a hard maximum before save (`Scheduling/PmScheduleSupport.cs:94-101`); never consolidated; change control by proposal. The citation is free text.
- The pack-PM path is not used: `PackPmDefinitions` refuses a regulated definition without hard maximum and citation and skips one with no trigger (per grounding, `PackPmDefinitions.cs:55,113`); Healthcare HR2 precedent.

## Design

- Content: work order type `food_sanitation` ("Sanitation", `closeout_level routine`, not regulated) and the shell `food.sanitation_record` (FDA-18). No `pm_definitions` item. No key that names an interval, frequency, hard maximum or tolerance.
- A sanitation PM is a tenant PM on the normal form. A sanitation crew is a team of users (`AssigneeTeamId`).
- The structure test scans the whole shipped Food file for `pm_definitions`, `hard_max_value`, `interval`, `frequency` and fails on any hit (planted control included).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Planner lens (Marcus Delacroix persona): "compliance against what?" is the right question, so the pack ships no frequency; the report of done against due needs a stated rule for cancelled and merged tasks [SME]. Safety lens (Walter Fontaine persona): the customer's hard maximum must show with its source text [SME].

## Acceptance

### FDA-17-AC1: a new sanitation PM has no default interval
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, the Food pack on, Priya Nair (planner, scheduling.create), and the shipped content
- **When** Priya opens a new PM with work order type "Sanitation" and saves it with a target and no trigger, then with a calendar trigger she types
- **Then** the first save is 422 asking for a trigger (no interval is pre-filled), the second saves with exactly her interval, and the structure test on the shipped Food content finds no `pm_definitions`, hard maximum, interval or frequency key

### FDA-17-AC2: a regulated sanitation PM shows its source text; incomplete input is refused (negative)
- **Given** Priya creating a regulated sanitation PM for conveyor CV-3
- **When** she saves it without a citation, then without an effective date, then with hard maximum 7 days, citation "customer procedure SOP-CLEAN-12" and effective date 2027-01-04
- **Then** the first two answer 422 naming the missing field and nothing is stored, the third saves and the PM page shows the hard maximum with the text "customer procedure SOP-CLEAN-12"

### FDA-17-AC3: change control, replay, actors and isolation
- **Given** the active regulated PM from AC2, a create call with operation id OP-171, an AI draft request, an import row targeting the PM's hard maximum, Nadia Cole (administrator of Bravo) and Ravi Menon (Alpha, Plant 2 only)
- **When** the create call is sent three times; Priya changes the hard maximum; the import and the AI request try the same; Nadia and Ravi read the PM
- **Then** one PM exists; Priya's change becomes a proposal (the existing change control), the import becomes a proposal or is refused and the AI request is refused 403 with an audit row; Nadia and Ravi get 404 with the same body; control: Priya reads the PM, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA17_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
