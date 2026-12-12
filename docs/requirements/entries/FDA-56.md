---
id: FDA-56
title: "Automation limits (rules, imports, AI cannot act on protected fields)"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-56; grounding G5 (FDA-56); Addendum PD10, PD1, PD22, PD28; spec R8 3.8, 4.8"
tag: PARTIAL
decisions: ["PD10","PD1","PD22","PD28","DI2","DI4","DI6","PD14 (decision register)","PLT-60","AIF-04","RR2","HR28"]
owner-overlap: "FDA-04 and FDA-06 (R5 flags), FDA-24..28 (R6), FDA-39..41 (R7), FDA-57; REC-49 AI guard (R4)"
screens: ["inventory/calibration", "assets/:id (flags)"]
components: ["RegulatedActorGuard on CalibrationService writers","ProtectedAttributeGuard on SetInstrumentAsync","FoodProtectedWrites table and matrix test","food.action.refused event","ai_draft false pins"]
---

# FDA-56 - Automation limits (rules, imports, AI cannot act on protected fields)

## Requirement

Rules, imports and AI cannot set or change the food-contact flag, a tolerance, a calibration result, a due date or hard maximum, a retention setting, a correction or corrective action classification or decision field, or a release or review signature; they cannot sign or close a pack record. AI may draft general checklists for human approval but never writes sanitation, calibration, changeover or corrective action procedures. Acceptance (F2): the permission test shows each protected write refused for actor types rule, import and AI. Priority: Must (Pack-1). Source: DI2, DI4, DI6; PD14; PLT-60. Open: Q12.

## Grounding

- Person-only flag guard exists (`SharedKernel/ProtectedAttributeGuard.cs:5-42`, re-read: User only, refused sources, 403 `protected_attribute_person_only`); regulated pack records refuse every non-person (`RegulatedActorGuard`, re-read). `ActorKind` has seven values (`SharedKernel/Core.cs:37-50`, re-read).
- `CalibrationService` has no person guard (no hit for the guard types or `ActorKind` in the file, re-read by grep): an API key with `assets.edit` or `inventory.create` could set the instrument flag or record a calibration.
- AI: PEN-06 gives no route to calculations; HR28 pins `ai_draft: false` and `NeverSettable` (per grounding).

## Design

- When the Food pack is on at the instrument's site: `RegulatedActorGuard.Ensure(kind, source)` at the head of calibration `RecordAsync`, `EditAsync`, `ApproveAsync` and the tolerance and next-due writers (403 `regulated_action_person_only`); `ProtectedAttributeGuard.EnsurePerson(kind, source)` on `SetInstrumentAsync` (403 `protected_attribute_person_only`). Non-Food tenants and Food-off sites are unchanged (PD1, RC6); the code split (RC2) is disclosed.
- Each refusal writes one `food.action.refused` row in its own unit; a refusal whose audit row cannot be written is a 500, never a clean 403 (PD10).
- Table `FoodProtectedWrites` lists every protected write (flags, `food_grade`, calibration writers, tolerance, due date, hard maximum proposal, retention setting, classification and decision fields, reclassify, sign, close, release-step skip, review signature, `use_discontinued_on`); a matrix test drives each row with all seven actor kinds and the refused sources; a scan fails a protected writer with no row.
- AI pins: `ai_draft: false` on every Food layout and template; no Food procedure writer on the AI allow-list (Q12 open, reading DI6 conservatively).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): a correction or decision that a machine could change is not a record; every protected write is a person's act [SME]. Storeroom lens (Gwendolyn Hebert persona): the food-grade attribute on a part is protected like the contact flag, set with a reason [SME].

## Acceptance

### FDA-56-AC1: each protected write is refused for every non-person actor
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, instrument T-101, and for Alpha an API key, an automation rule, an import batch, a sync caller, an AI actor, a system job and an operator
- **When** each tries to set the instrument flag, record, edit and approve a calibration, set tolerance and next due, change a retention setting and set a corrective-action decision field
- **Then** every call is refused (403 `protected_attribute_person_only` for the flag, `regulated_action_person_only` for the rest), exactly one `food.action.refused` row per attempt names actor kind, source, action and target, nothing changes and no queue entry exists

### FDA-56-AC2: a person is allowed (control)
- **Given** Elena Ruiz and Aisha Khan, persons with the rights
- **When** Elena sets the instrument flag and Tom records a calibration that Aisha approves
- **Then** all three succeed, each audited with the person's id; a person acting through an import source is refused like an import

### FDA-56-AC3: a refusal whose audit row cannot be written is a 500 (negative)
- **Given** a fault injected into the refusal audit unit of the test host
- **When** an API key tries to approve a calibration
- **Then** the response is 500, not a clean 403, nothing is changed, and the structural test records that the refusal path is audited before it answers

### FDA-56-AC4: Food-off site and other tenants keep today's behaviour (control)
- **Given** a site where the Food pack is off, and organization Bravo with the Food pack off
- **When** an API key with `inventory.create` records a calibration there
- **Then** it behaves as before this round (allowed by permission), no `food.action.refused` row is written, and the matrix test marks the case as the Food-on-only rule

### FDA-56-AC5: tenant isolation with a control
- **Given** Alpha's instrument and Nadia Cole (Administrator of organization Bravo) acting as a person
- **When** Nadia sets the flag and approves a calibration on Alpha's instrument id
- **Then** 404 with the same body as unknown, nothing changes, and no refusal row is written for Alpha; control: Elena sets Alpha's flag, 200

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA56_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
