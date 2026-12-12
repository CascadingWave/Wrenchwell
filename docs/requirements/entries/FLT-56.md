---
id: FLT-56
title: "Protected attributes change only through the approval path, never by import, bulk edit, rule or AI"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R1"
status: Resolved
source: "F4 file row FLT-56 (F4-I); grounding G1 (FLT-56); CORE AST-08, AST-11, AST-12, PMS-13, PLT-22"
tag: PARTIAL
decisions: ["FLD2", "FLD3", "FLD7", "Run 13 Addendum FL3", "Run 13 Addendum FL23", "Run 12 Addendum S27", "PEN-39", "RS (roles, audit)"]
owner-overlap: "AST-08, AST-11, AST-12 (protected flags and safety-critical), PMS-13 (regulated PM approval), PLT-22, PEN-39 (pack flag guard), FLT-25 and FLT-46 (settings, R2 and R4), FLT-58 (AI and rules limits, R5)"
screens: ["Asset detail (existing; protected fields show who may change them)"]
components: ["ProtectedAttributeGuard", "ProtectedFieldGuard (new, Assets)", "AssetService.UpdateAsset", "AttributeValueService", "AssetImportTemplates", "RulesService (draft and approve, reuse)", "RegulatedActorGuard"]
---

# FLT-56 - Protected attributes change only through the approval path, never by import, bulk edit, rule or AI

## Requirement

**Protected attributes.** The fleet-class flag, bus flag, "operates on public roads" flag, ownership, disposal date and reason, retention anchor, hard maximums and their sources, qualification bases and the pack setting choices of FLT-25 and FLT-46 change only through the approval path. CSV import, bulk edit and rules cannot change them directly; every change records the actor type. Extension point: AST-08, AST-12, PMS-13, PLT-22.

Priority (F4 file): Must (Pack-1)

Source (F4 file): CORE AST-08, AST-11, AST-12, PMS-13, PLT-22; PR03 3.5, 7.5

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: protected pack flags and attributes with the person-only guard, import and rule refusal by source, audit with actor kind, two-person approval of rule sets. NET-NEW (Round 1 glue): a person-only guard on `UpdateAsset` for the class and `safety_critical`, the same guard on the attribute service, protection of fleet fields by class data, and the registration of the pack setting rule sets.

- Pack flags: `ProtectedAttributeGuard` `SharedKernel/ProtectedAttributeGuard.cs:9-31` (a person only; import, rule, sync and AI refused by source, `IsAllowed(kind, source)` line 19); writers `AssetService.SetPackFlagAsync` `AssetService.cs:330-359`, `ClearPackFlagAsync` `:374`, refusal audited with `actor_kind` and `source` (`:398-400`); flag `protected` from the manifest (`FlagItem`, `PackManifestValidation.cs:~455`). PEN-39 Resolved.
- Import never sets safety critical or a pack flag: `AssetImportTemplates.cs:38-40,80` (`const bool safety = false`), update keeps `a.SafetyCritical` (`:194`).
- Attribute protection by actor kind only: `AttributeValues.cs:79`.
- Not protected today: `asset.AssetClassId` is overwritten by edit (`AssetService.cs:~250`) and by CSV import (`AssetImportTemplates.cs:165,308`); `asset.SafetyCritical` is overwritten by `UpdateAsset` with no `ProtectedAttributeGuard` call (`AssetService.cs:262`; the only calls are lines 333, 374, 398); `DisposalDate` and `DisposalMethod` are written by `DisposeAsync` (person, `assets.edit`).
- `RegulatedActorGuard.Ensure` is used across Assets, Retention and Work; rule sets: draft by one person, approve by another with `approvals.EnsureSeparateApprover` (`Rules/RulesService.cs:100-120`); packs ship `ruleSets`.

F4- findings:
- F4-FLT-56-1: "fleet-class flag" and "vehicle asset class" are different things in code (class is `asset_class_id`, a flag is `asset_pack_flag`). R1 rules: the class is the marker of a fleet vehicle (FL2), so the "fleet-class flag" of this row is the class membership; `fleet_bus` and `fleet_public_road` are pack flags (protected). Change of class of a vehicle is protected.
- F4-FLT-56-2: AST-11 says safety critical is protected from import, bulk edit and rules, but `UpdateAsset` has no person-only guard: an API key with `assets.edit` can set it. R1 closes this for every asset (AST-11 intent).
- F4-FLT-56-3: "bulk edit" is not found in Assets; the guard is placed on the service, so any future bulk path is covered.
- F4-FLT-56-4: regulated PM fields (hard maximums and sources) are already guarded by PMS-13 approval in the scheduler; R1 verifies it and adds no code.

## Design

- Protected asset fields, as data: class `pack_config.protected_fields` (Fleet R1: `asset_class_id`, `safety_critical`, `disposal`, `attribute:ownership`, `attribute:owner_name`, `attribute:company_number`, `attribute:marked`, `attribute:year`); plus `safety_critical` and `asset_class_id` change on any asset that is, or becomes, a member of a class with `fleet_class: true` (class change of ordinary assets is unchanged, so core imports keep working); `safety_critical` is guarded on every asset (AST-11).
- `ProtectedFieldGuard` (Assets) is called by `UpdateAsset`, the attribute service, `DisposeAsync`, the batch attribute route and the import update path: it requires `ProtectedAttributeGuard.IsAllowed(kind, source)` (a person acting directly), then the verb (`fleet.edit` for fields and attributes, `fleet.approve` for dispose) at the asset's site, then a reason of 10 to 500 characters for a class or safety-critical change. A refusal answers 403 `regulated_action_person_only` and writes `assets.protectedfield.refused` (own transaction, actor kind, source, field).
- Flags `fleet_bus` and `fleet_public_road` (`flag_definitions`, `protected: true`, applies to asset); set and cleared through the existing `SetPackFlagAsync` (person only), audited as built.
- Pack setting choices: R1 registers rule sets `fleet.dvir.no_defect_check` (default on, FLD2) and `fleet.qualification.block_unqualified` (default off, FLD3) in the pack `ruleSets` key; they change only through the existing draft and approve path with `EnsureSeparateApprover` (a drafter cannot approve). R2 (FLT-25) and R4 (FLT-46) consume them. Hard maximums and qualification bases stay on their existing approval paths (PMS-13, the qualification requirement tables); R1 only tests that they are not reachable by import, rule or AI.
- Rules and AI: rules stay limited to notify, assign, set_field and create_work_order (FL23); `set_field` on a protected field is refused by the same guard (source `rule`); the AI actor is refused by source.
- API: no new route besides the batch route of FLT-13; existing `PUT /assets/{id}` now answers 403 for protected changes by non-persons. Audit: `assets.protectedfield.changed` (field, old, new, reason, actor kind, source; same transaction), `assets.protectedfield.refused`. Retention: audit as built. RS: roles, audit, identity (person only); the refusal list is part of the Gate 5 "Rulings for Owner" input.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Priya Nair [SME]: a key with `assets.edit` flipping a safety flag is the finding a security review writes; the guard belongs on the service, not on each route [INF].
- Walter Fontaine [SME]: the actor type on the audit row is what lets an auditor tell a person's decision from an import's side effect [INF].

## Acceptance

### FLT-56-AC1: person-only on safety critical and class (source acceptance)
- **Given** vehicle T-101 (class Vehicle, safety critical false) and an API key with `assets.edit` and `fleet.edit` at Depot North
- **When** on 2027-02-10 the key sets `safetyCritical` true and changes the class to Trailer
- **Then** both are 403 `regulated_action_person_only`, the asset is unchanged, and two `assets.protectedfield.refused` rows carry actor kind "api_key", the field and the route as source

### FLT-56-AC2: a person changes it with a reason, audited
- **Given** Hannah Pruitt with `assets.edit` and `fleet.edit` at Depot North
- **When** she sets safety critical true without a reason, then with reason "Carries passengers on the shuttle route"
- **Then** the first is 422 (reason of 10 or more characters), the second saves and writes one `assets.protectedfield.changed` row with old false, new true, her user and actor kind "user" in the same transaction

### FLT-56-AC3: import, bulk and rule paths cannot change protected fields (negative)
- **Given** a CSV import run by Hannah with a changed class and `ownership` for T-101, and a rule with action `set_field` on `safety_critical`, and an AI-drafted change request
- **When** the import runs, the rule fires and the AI submits
- **Then** the import row for T-101 imports no protected value and reports "Class and ownership of a fleet vehicle cannot change by import"; the rule action and the AI request are refused with source "rule" and "ai"; three `assets.protectedfield.refused` rows are written; an ordinary asset's non-protected import columns still import (negative control)

### FLT-56-AC4: pack settings need two people
- **Given** rule set `fleet.dvir.no_defect_check` (default on) and administrators Dana Whitfield and Luis Ortega, both with `rules.administer`
- **When** on 2027-03-01 Dana drafts "off" and tries to approve it, then Luis approves
- **Then** Dana's approval is 409 `approver_must_differ`, Luis's approval makes it effective from its date, both actions are audited, and the platform default stays on until then

### FLT-56-AC5: isolation with negative control
- **Given** Alpha's vehicle T-101 and an administrator of Bravo, and an Alpha user with `fleet.edit` at Depot South only
- **When** each changes a protected field of T-101 or drafts a change to Alpha's rule set
- **Then** both get 404 with the same body, no audit row is written for Alpha's data, and Bravo's own rule set is untouched; negative control NC1 (Hannah changes her vehicle, 200) and NC2 (Dana drafts, 200)

### FLT-56-AC6: concurrency and rollback
- **Given** two persons changing the class of T-101 with the same `rowVersion`, and a failing audit writer
- **When** both are sent, then one is sent with the failing writer
- **Then** the first wins and the second gets the existing 409; with the failing writer the field change and its audit row roll back together

## Deferred

Verification end to end (AI certify, rule sign or move date, import changing a protected attribute against every Fleet record type) is FLT-58 in R5; R1 builds the mechanism and the asset-side tests. The two settings are consumed by FLT-25 (R2) and FLT-46 (R4).
