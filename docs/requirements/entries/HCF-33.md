---
id: HCF-33
title: "Door list CSV import; flags set by a person in bulk"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-33; G4 HCF-33; Addendum HR18"
tag: PARTIAL
decisions: ["HR18","RR2","PLT-31"]
owner-overlap: "HCF-30, AST-08 import, ClassPackRules, SetPackFlagAsync"
screens: ["Import (existing)","Asset list bulk action: Set door flags"]
components: ["asset import template","PackFlagBulk service and route"]
---

# HCF-33 - Door list CSV import; flags set by a person in bulk

## Requirement

A CSV import creates door assets. The two flags are protected attributes, so an import cannot set them. F6 said the approval path (PMS-13 pattern); no approval queue exists (HR18, RR2), so imports create doors WITHOUT flags and a person-only bulk flag action sets them. Dry run and error report as in PLT-31. Priority Should.

## Grounding

Tag: PARTIAL. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- The asset import template ignores `safety_critical` and any pack flag column with a header warning (`Assets/AssetImportTemplates.cs:36-42`, `:80`); a protected value from import is refused 403 `protected_attribute_person_only` with one audit row (`Assets/ClassPackRules.cs:119-133`, called `AssetService.cs:153-156`).
- Single flag set: `Assets/AssetService.cs:438`. Nearest approval pattern (M255 second-person staging) is not used (alternative for Owner).

## Design

Code: `PackFlagBulk.BulkSetAsync` and route `POST /api/v1/assets/pack-flags/bulk` `{flag_code,set,asset_ids[<=200]|filter,reason}`; each door goes through `SetPackFlagAsync` so every refusal is the single-flag one; per-door result `set|unchanged|refused|not_found`; one audit row per door plus summary `assets.packflag.bulk`; `RequiresOperationId().ReplayCreatedAsOk()`. Not-visible and foreign ids are `not_found`, identical to unknown. Non-person sources 403 `regulated_action_person_only`. Concurrency: per-door transaction and row version; racing admins give one set and one unchanged. Import: class column `hcf_door`, flag columns ignored with warning, hardware type importable (not protected).

## Acceptance

### HCF-33-AC1: import creates doors without flags
- **Given** a CSV of 20 rows with class `hcf_door` and a column asking for the corridor flag
- **When** Dev Patel runs the dry run then commits
- **Then** 20 doors exist, none carries a flag, the warning names the ignored column, and the error report lists nothing refused

### HCF-33-AC2: bulk flag by a person
- **Given** the 20 imported doors
- **When** Dev Patel selects them and sets `hcf_door_corridor` with reason "corridor doors per floor plan rev 3"
- **Then** 20 results `set`, 20 flag audit rows and one `assets.packflag.bulk` row with counts 20/0/0

### HCF-33-AC3: non-person and protected value refused (negative)
- **Given** an import row that supplies a protected value, and the bulk route called with an API key and with a rule source
- **When** each runs
- **Then** the import row is refused 403 `protected_attribute_person_only` with one audit row, the bulk calls are 403 `regulated_action_person_only`, no flag changes

### HCF-33-AC4: cross-org, cap and replay
- **Given** a request of 201 ids, a request including door D-901 of org B, and a request replayed with one operation id
- **When** each is sent
- **Then** 201 ids is 422, D-901 is reported `not_found` like an unknown id with no change, and the replay writes no second audit row

## Deviations and open points

None beyond the round spec section 11.

## Deferred

Second-person staged flag acceptance (M255 pattern); creating doors with flags from the file.

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
