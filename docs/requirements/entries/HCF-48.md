---
id: HCF-48
title: "AI limits proven structurally"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-48; G1 HCF-48; Addendum HR28"
tag: REUSE
decisions: ["HR28","DI2","DI4","DI6","AIF-08","RR29"]
owner-overlap: "HCF-17, HCF-19..25 (R1, R2 types), REF-70 (Run 14), RegulatedActorGuard"
screens: ["No AI draft control on Healthcare records"]
components: ["RegulatedActorGuard","ai_draft layout key","NeverSettable list","HealthcareR3GuardTests"]
---

# HCF-48 - AI limits proven structurally

## Requirement

AI never sets or changes the life-safety flag, regulated flag, hard maximums, the 10-hour threshold, an impairment start or end, a response, a fire watch entry or a sign-off; never drafts fire control plan text, inspection templates, test procedures or the fire watch log; never computes durations. A person-confirmed AI summary of a closed record is allowed only under AIF rules. Priority Must.

## Grounding

Tag: REUSE. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- `SharedKernel/RegulatedActorGuard.cs:17` (allow-list User), `:23` refused sources `import_batch, rule, sync, ai, system`; pack records through `RegulatedActorGate` (`Retention/PackRecordR12Support.cs:277-355`), one refusal row per refused request.
- `ai_draft` layout key: loader refuses `true` on regulated or undeclared types (`Packs.Contracts/PackManifestValidation.cs:366-368`).
- Pins to clone: `Tests.Structural/Run14RoundR7Tests.cs:186-227`, `Tests.Integration/Run14/RefrigerantR7Ref70Tests.cs:44-107`; `Automation/AutomationModel.cs:127` `NeverSettable`. No AI module exists (not found by `Modules.Ai`).

## Design

Tests plus a list extension. Table-driven from loaded content and the endpoint registry: (1) every regulated Healthcare layout has `ai_draft: false`; (2) no AI registration names a Healthcare type or route; (3) every Healthcare `protected_fields` item and regulated layout field is in `NeverSettable` or absent from `settable_fields` (today priority only); `NeverSettable` gains the Healthcare names (final spellings follow R1 and R2 codes); (4) hour-limit key, hard maximum and flags are refused for rule, import, sync, ai, system and API key sources with one audited refusal each and succeed for a person with the verb; (5) `impairment_elapsed` is refused for non-person actors 403 `calculation_actor_not_allowed`; (6) the AIF closeout-assistant half is recorded as owed until an AI feature exists.

## Acceptance

### HCF-48-AC1: AI actor cannot change the 10-hour limit
- **Given** the hour clock template for sprinkler impairments with limit 10 hours
- **When** an AI actor calls the template update path with 12
- **Then** 403 `regulated_action_person_only`, one `records.regulatedaction.refused` row, the stored value stays 10; the administrator succeeds through the reasoned second-person path (positive control)

### HCF-48-AC2: all regulated layouts carry ai_draft false
- **Given** the loaded Healthcare content
- **When** the structural test lists every regulated record type
- **Then** each has `ai_draft: false`, a manifest with `ai_draft: true` on one is refused by the loader, and the frontend feature tree has no draft control (negative)

### HCF-48-AC3: AI cannot set protected flags or run durations
- **Given** asset G-7 (generator) and an impairment record
- **When** an AI actor sets the life-safety flag and calls `impairment_elapsed`
- **Then** both are refused and audited, no value changes, and Maria Ortega (person) sets the flag successfully

### HCF-48-AC4: cross-org and replay
- **Given** a refused request replayed five times with one operation id, and an AI actor aimed at org B's asset
- **When** both run
- **Then** one audited refusal per distinct request id, and the org B asset answers 404 before any refusal detail

## Deviations and open points

None beyond the round spec section 11.

## Deferred

Enforcing the AIF-12 draft hiding in a real assistant (AIF-14 not built); any AI feature.

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
