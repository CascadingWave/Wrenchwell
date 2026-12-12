---
id: ONB-R7-2
title: "Starter asset class library the licensee fills (opt-in, editable, never overwrites)"
module: "Assets (asset classes); Platform onboarding"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Business_Requirements/cmms-business-requirements-H-platform.md:110 (PLT-54 'a starter class library the licensee fills'); CR-06 competitive review; Run 6 PLT-54 deferral; grounding_B.md ONB-R7-2; code Modules.Catalog/AssetClassService.cs:73-93, Modules.Catalog.Contracts/CatalogContracts.cs:117, Api/Endpoints/LocationEndpoints.cs:45-63, Modules.Config/ConfigBaseline.cs:160-195 (pattern only)"
parent: "PLT-54 (Run 6 partial). Round R3 (onboarding)."
decisions: ["RB-9", "D20", "RB-14 (first-steps links here)"]
owner-overlap: "AST-xx asset classes (Run 2), PLT-44 templates, ONB-R7-4 (first steps), ONB-R7-5 (import of classes by CSV remains the other route)"
screens: ["scr-ast-class-list", "scr-ast-class-form"]
components: ["ClassLibrary.json (new embedded data)", "ClassLibraryService (new, Modules.Catalog)", "AssetClassService.CreateAsync (REUSE)", "asset class list page (REUSE, one action added)"]
---

# ONB-R7-2 - Starter asset class library

## Requirement

A new organization starts with no asset classes (grounded: no starter classes ship; `Pump`, `Conveyor`, `Compressor` appear only in demo seed `Tools/DevSeed.Assets.cs` and import examples). The library is a shipped, read-only list of about 40 common classes (name, group, description, naming convention) the administrator browses and adds from. It is data the licensee FILLS: adding creates ordinary classes the organization owns and edits.

**REUSE (confirmed):** `AssetClassService.CreateAsync` (name uniqueness by `NameNormalized`, audit `asset_class.created`, downtime rate call), `SaveAssetClass` (`CatalogContracts.cs:117`), naming placeholders (`Catalog/NamingConvention.cs:13`), routes group `/asset-classes` (`LocationEndpoints.cs:45-63`), class list and form screens, `ConfigBaseline.cs:160-195` (starter pattern: respects edits; NOT copied because classes must not auto-seed, RB-9), CSV class import (stays the bulk route).
**NET-NEW (not found by starter, class library, asset_class_template, ClassTemplate, StarterClass):** `Modules.Catalog/ClassLibrary.json` (version, entries `{code, name, group, description, naming_convention}`, 8 groups), `ClassLibraryService` (state per entry, add), routes `GET /asset-classes/library` and `POST /asset-classes/library/add`, an "Add from library" panel on the class list, event `catalog.assetclass.library_added` (one per add request: count, codes, library version, never names). No table, no migration.

Rules (RB-9): nothing is created without an explicit pick and confirm; an entry whose normalised name equals an ACTIVE or RETIRED class is skipped and reported (never merged, never revived); no parent, no criticality, no default fields, no rate; each created class audits `asset_class.created` with `source: class_library` and the entry code; at most 60 entries per request; library entries use only naming placeholders the service already accepts (a structural test validates every entry through `PlaceholdersAsync` rules).

## SME lens notes

AI persona lenses, not experts. Tags: [V] [SME] [INF] [U].
- Anil Raman [SME]: classes decide the data quality for years; a starter list saves the first afternoon but the plant must rename to its own words, so they land as plain editable classes [INF].
- Marcus Delacroix [SME]: a class that quietly appears on its own (auto-seeding) pollutes KPIs by class; opt-in avoids that [INF].
- The entry list is an orchestrator default for the maintenance trade; practitioner review is owed [U].

## Acceptance

### ONB-R7-2-AC1: Red test, library lists states and adds only the picked entries
- **Given** an organization with the active class "Pump" and a retired class "Motor", and an Administrator
- **When** the administrator opens the library and adds the entries Pump, Motor, Conveyor
- **Then** the list showed Pump as Present, Motor as Retired and Conveyor as Available, the result is `added: [Conveyor]`, `skipped: [Pump present, Motor retired]`, one class Conveyor exists with the library naming convention and `source: class_library` in its create audit payload, Pump and Motor are byte-for-byte unchanged (row version unchanged), and one `catalog.assetclass.library_added` event exists (`R7ClassLibraryTests`)

### ONB-R7-2-AC2: Nothing appears on its own (negative)
- **Given** a freshly provisioned organization, a platform upgrade run and a login by an administrator
- **When** nothing is picked
- **Then** the asset class list is empty, no class, field, rate or event exists from the library, and opening the library panel alone writes nothing

### ONB-R7-2-AC3: Permission (negative)
- **Given** a person with `asset_classes.view` only and a person with `asset_classes.create`
- **When** each calls the library list and the add route
- **Then** the viewer reads the library but add answers 403 with nothing created, the creator succeeds, and a person with neither verb gets 403 on both

### ONB-R7-2-AC4: Limits and bad input
- **Given** an add request with 0 codes, 61 codes and an unknown code
- **When** each is posted
- **Then** 0 answers 422 `library_nothing_selected`, 61 answers 422 `library_too_many`, an unknown code is skipped as `unknown_code` while the other codes are added, and the same request sent twice with the same `X-Client-Operation-Id` returns the first result with one audit event

### ONB-R7-2-AC5: Added classes are ordinary and editable
- **Given** a class created from the library
- **When** the administrator renames it, retires it and imports a CSV class of the same name afterwards
- **Then** rename and retire work through the normal class screens, the library marks it Present or Retired by the new name rules, the CSV import reports the duplicate as it does for any class, and no library code overwrites it

### ONB-R7-2-AC6: Isolation
- **Given** organization A added Conveyor and organization B did not
- **When** B opens its library
- **Then** B sees Conveyor as Available, no A class or event is visible to B, and a direct class id of A answers 404 for B (existing class isolation tests stay green)

### ONB-R7-2-AC7: Library data is valid (structural)
- **Given** the shipped `ClassLibrary.json`
- **When** the structural test reads it
- **Then** codes are unique, names are unique after normalisation, every naming convention passes the placeholder rules, no entry has more than the five declared properties, and the file is an embedded resource (no network, no new package)

## Permissions

Read: `asset_classes.view`. Add: `asset_classes.create`. No new verb.

## Blast radius

Class list screen (one action), audit event catalog (one name), isolation coverage unchanged (no table). Risk Low.

## Screens

`scr-ast-class-list` (panel, flagged novel at Gate 2, built from existing tokens: `ww-card`, `ww-check` groups, `ww-status` chips, a specific-verb primary button), `scr-ast-class-form` (unchanged, the edit target).

## Out of scope here

Custom fields, criticality, downtime rates or PM templates per class (RB-9); a library for locations, parts or checklists; editing the library; a translated library (English only, P3).

## Open questions

- The entry list needs practitioner review (maintenance, food, healthcare naming differs).

## Test notes

integration: AC1 to AC6 with a failing negative control for B. structural: AC7. frontend: panel states (Available, Present, Retired, result banner). e2e: chain `run7-b1` part 2 (add three classes, then print their assets later).

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3ClassLibraryTests red first then green (shipped read-only library of 43 entries, opt-in add, never overwrites, present and retired skipped); vitest classes spec; Playwright run7-r3 adds 3 starter classes (desktop and 320 px panel).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
