---
id: FLT-10
title: "The pack ships structure, not standards text; empty templates and pack content checks"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-10 (F4-A); grounding G1 (FLT-10, FLT-09 finding 4); CORE PMS-19"
tag: PARTIAL
decisions: ["FLD7", "Run 13 Addendum FL1", "Run 13 Addendum FL14", "Run 13 Addendum FL26", "SAF-15 (Run 12 S1)"]
owner-overlap: "PMS-19 and SAF-57/R4 (starter templates), WOM-13 (checklist templates), SAF-14 and SAF-15 (loader, starter marker, tripwires), FLT-23 (DVIR layout, R2), FLT-35 to FLT-43 (inspection layouts, R3)"
screens: ["Checklist templates (existing admin screen, empty template message)"]
components: ["PackManifestValidation (tripwire, starter label)", "ChecklistTemplatesPackHandler (empty_allowed)", "Wrenchwell.Packs.Content/fleet/fleet.pack.json", "SafetyPackStructureOnlyTests (copied for Fleet)"]
---

# FLT-10 - The pack ships structure, not standards text; empty templates and pack content checks

## Requirement

**The pack ships structure, not standards text.** It ships field layouts, the starter DVIR item list (the eleven parts and accessories 396.11(a)(1) says the report covers, plus "other"), empty periodic inspection and brake inspection templates, and the retention defaults in FLT-22. It ships **no appendix A text** (not collected) and no state inspection standards. The licensee loads its component list. Extension point: PMS-19, WOM-13.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(1)(i) to (xi); 396.17(a); CORE PMS-19; SME:TB

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: layouts, `checklist_templates` with the `starter` marker, the structure-only tripwire and its structural test. NET-NEW: a Fleet pattern in the tripwire, the starter label as pack data, `empty_allowed` per template, and the Fleet content file with the starter list. Round 1 ships the DVIR starter list and the two empty templates; the layouts for the DVIR, periodic and brake records arrive in R2 and R3 and the retention defaults in R3 (FLT-22).

- Field kinds and layout keys are data (`PackManifestValidation.cs:20,254-290`; `Retention/PackRecordR12Support.cs:40-110`).
- Checklist templates provisioned at switch-on and attached to a class: `Work/PackChecklistTemplates.cs:12-100`; `Validate` refuses a template with no steps (`:50-54`, "must list at least one step").
- Tripwires on folder files: free text over 400 characters and `\b\d{2}\s*CFR\b|\b1910\.\d+` outside `citation` (`PackManifestValidation.cs:17,41-43,584-588`); `starter: true` needs the exact label (`:575-577`); structural test `Tests.Structural/SafetyPackStructureOnlyTests.cs:14`.
- The starter label constant is the Safety wording "starter, review by your safety person" (`PackLoaderContracts.cs:62`, `PackStarter.Label` in `EquipmentR12.cs`).
- Shipped example of a pack file: `Wrenchwell.Packs.Content/safety/safety_energy_control.pack.json`. No `fleet/` folder exists yet.

F4- findings:
- F4-FLT-10-1: "empty periodic and brake templates" cannot be shipped today (`PackChecklistTemplates.cs:50-54`). R1 adds `empty_allowed: true` per template; an empty template can be attached and edited but not started (422 `template_empty`).
- F4-FLT-10-2: PMS-19 is a Could row; the mechanism it names (`checklist_templates`, `pm_definitions` with `starter`) exists through Run 12, not through PMS-19.
- F4-FLT-10-3: the F4 row cites the clause for the eleven items, but the tripwire does not catch `396.` strings. R1 widens it (FL14), so the starter list carries part names only.
- F4-FLT-10-4: the starter label says "safety person"; a Fleet file needs its own wording.

## Design

- Content file `fleet/fleet.pack.json`, version 1.0.1, R1 part: `notices` (FLT-08), `flag_definitions` (FLT-56), `asset_classes` and `attribute_definitions` (FLT-12, 13), `config_lists`, `role_templates` (FLT-57), `rule sets` (FLT-56) and three `checklist_templates`: `fleet_dvir_starter` with 12 steps and the two empty templates `fleet_periodic_inspection` and `fleet_brake_inspection` (`empty_allowed: true`, zero steps).
- Starter DVIR list (names only, `step_type: check`, `starter: true`, in this order): service brakes including trailer brake connections; parking (hand) brake; steering mechanism; lighting devices and reflectors; tires; horn; windshield wipers; rear-vision mirrors; coupling devices; wheels and rims; emergency equipment; other. Eleven part names from the source plus "other"; no paragraph numbers, no acceptance criteria, no limits.
- Tripwire (additive, all packs): `\b396\.\d+` and `\bappendix\s+A\b` outside the `citation` property are refused with file and JSON path; the existing CFR and 1910 patterns and the 400-character limit stay. Safety files already pass (structural test over every shipped file).
- Starter label as data: pack header `starter_label` (string); the validator compares a `starter: true` object to the header value, or to the Safety string when the header has none (Safety files unchanged). Fleet value: "starter, review by your fleet manager".
- Empty templates: `ChecklistTemplatesPackHandler` accepts zero steps only with `empty_allowed: true` and `starter: true`; start of an inspection from a template with no steps is refused 422 `template_empty` ("This template has no components yet. Add the components your fleet inspects under Checklist templates."); the licensee adds steps through the existing template editor (new template version; version 1 stays).
- API: no new routes. Audit: `platform.packcontent.loaded` and `.refused` (existing); the template version event (existing) on licensee edits. Retention: none new. RS: audit; the structure-only rule is a pack rule (AI and rules cannot draft regulated text, FL23, tested in R5).
- Strings: `core/strings/fleet.ts`; structural test `FleetPackStructureOnlyTests` scans the pack file and the Fleet strings for `396.`, `appendix A`, "compliant", "compliance", "certified compliant" (case-insensitive) outside `citation`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the eleven names are what every fleet already recognises; the licensee's own component list is theirs to load and own [INF].
- Walter Fontaine [SME]: an empty template that "starts" and looks complete would be worse than a refusal; the message must say the licensee still has to load components [INF].

## Acceptance

### FLT-10-AC1: starter DVIR list ships, names only (source acceptance)
- **Given** the Fleet pack switched on at Depot North on 2027-02-01
- **When** Dana opens Checklist templates
- **Then** template "DVIR starter list" has 12 steps in the order above, each a check step marked starter with the label "starter, review by your fleet manager", and no step text, description or label contains a digit sequence like "396" or the words "appendix" or "compliant"

### FLT-10-AC2: empty periodic and brake templates load; an unflagged empty template is refused (negative)
- **Given** the Fleet file with `fleet_periodic_inspection` and `fleet_brake_inspection` (`empty_allowed: true`, no steps), and a test file with an empty template without the flag
- **When** both load, and then Omar Haddad's supervisor starts an inspection from `fleet_periodic_inspection` on vehicle T-101
- **Then** the Fleet file loads and both templates exist with zero steps; the test file is refused "template fleet_test_empty must list at least one step"; the start is 422 `template_empty` with the message above and no inspection record is created

### FLT-10-AC3: tripwire for Fleet standards text
- **Given** four candidate files: a statement "see 396.11(a)(1)(iii) for the list" in a body; the same text in `citation`; a statement "Appendix A: brake lining measurement table" ; a free-text field of 450 characters
- **When** each loads
- **Then** the first, third and fourth are refused with file and JSON path (`platform.packcontent.refused` each); the second loads; the structural test over `fleet/fleet.pack.json` and `core/strings/fleet.ts` finds no `396.`, no "appendix A" and no "compliant" outside `citation`; the Safety files still pass (negative control)

### FLT-10-AC4: starter label is pack data
- **Given** the Fleet file whose header says `starter_label` "starter, review by your fleet manager", and a copy of one Fleet starter object that carries the Safety label
- **When** both load
- **Then** the Fleet file loads; the copy is refused `starter label must read "starter, review by your fleet manager"`; every Safety `*.pack.json` loads unchanged with its own label

### FLT-10-AC5: the licensee loads its components; versions stay
- **Given** the empty periodic template (version 1) and an administrator with the template edit verb
- **When** on 2027-02-10 she adds components "Fifth wheel lock" and "Air brake chamber" and saves
- **Then** template version 2 lists both, version 1 is unchanged and empty, an inspection started afterwards uses version 2, and the existing template version event is written in the same transaction

### FLT-10-AC6: isolation with negative control
- **Given** Alpha's provisioned templates and an administrator of organization Bravo, which has the Fleet pack off
- **When** Bravo's administrator reads Alpha's template id, and creates an inspection from it
- **Then** both answer 404 with the unknown-record body and Bravo sees none of Alpha's templates; negative control NC1 (Alpha's administrator reads, 200) and NC2 (Alpha's administrator edits, 200)

## Deferred

The layouts for the DVIR, periodic inspection, brake inspection and the retention defaults are built by FLT-23 (R2), FLT-35 to FLT-43 (R3) and FLT-22 (R3); this entry ships the starter list, the two empty templates and the checks. Reading appendix A and loading it as content is a release gate (FLT-09), a process step.
