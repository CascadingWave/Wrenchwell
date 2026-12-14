---
id: PEN-39
title: "Pack flags are Must when the pack is on (protected attribute enforcement)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R4"
status: Resolved
source: "Module K PEN-39 (Must, Run 2); CG-32; F1 G16; SAF-09, 17; grounding K5 PEN-39 and AM-14"
tag: REUSE
decisions: ["Addendum D18", "Addendum D30", "Addendum D28"]
owner-overlap: "AST-12 (pack flags, Closed Run 1), AST-08 and AST-11 (protected attributes), PEN-40 (the same guard on locations), PEN-43 (attach by flag), PEN-46 (flag compare), PEN-34 (permit required flag), PLT-12 (pack switch)"
screens: []
components: ["AssetService.SetPackFlagAsync and ClearPackFlagAsync (guarded)", "ProtectedAttributeGuard (new, SharedKernel or Assets)"]
---

# PEN-39 - Pack flags are Must when the pack is on

## Requirement

Full source text: "**Pack flags are Must when the pack is on.** The AST-12 pack flags (life-safety, food-contact, lockout required, permit required, authorized-repair only) are enforced as protected attributes (AI and imports cannot set them, AST-08) whenever the matching pack is switched on". Priority: Must (Run 2). Open question: none.

## Grounding

Tag: REUSE. Most of the behaviour exists; what remains is a person-only guard, a structural proof that no other write path exists, and verification of what the grounding found.

- Registry: `platform.pack_flag_definition` (M002_PlatformRegistry.generated.sql:279: pack_id, code, name, meaning, source_citation, active); per asset `app.asset_pack_flag` (M008_AssetCore.generated.sql:144: asset_id, pack_flag_definition_id, note, cleared_at, `uq_asset_pack_flag_live`); retention seed system-seed.json:153.
- Enforcement when the pack is on: `AssetService.SetPackFlagAsync` (AssetService.cs:326-345): `if (!await packs.IsActiveAsync(def.Value.PackCode, loc.SiteId, ct)) throw new ValidationException("code", "This flag's pack is not switched on for this site.")`; audited `asset.pack_flag_set` and `asset.pack_flag_cleared` (AssetService.cs:342, 354); routes `POST /assets/{id}/flags` and `/flags/{code}/clear` (AssetEndpoints.cs:53-55); the pack switch screen lists flags (PackSwitchService.cs:99-113).
- Protected by omission: no import column for a pack flag (AssetImportTemplates.cs FieldColumns lines 63-67); `reservedCustomFieldLabels` blocks flag names as custom field labels (baseline-config.json:368-371; CustomFieldService.cs:150).
- No flag definition rows exist for life-safety, food-contact, lockout required, permit required or authorized-repair only in system-seed or code (searched); they are pack content, which the product does not ship (D30).

SAF findings for this row:

- SAF-39a: AM-14 and PEN-39 assume AST-12 needs enforcement; AST-12 is Closed (Run 1) and already refuses a flag whose pack is off. What remains is pack content (seed data, not shipped here) and the priority wording (AM-14).
- SAF-39b (for the Orchestrator, not decided here): AST-08 says imports cannot set the safety-critical flag, but the asset import has a `safety_critical` column that sets it (AssetImportTemplates.cs:49, :76, :167). Pack flags are safe by omission; `safety_critical` contradicts AST-08 and AST-11. It is a core asset attribute, not a pack flag, so this row does not change it; a ruling is requested.
- SAF-39c: "AI cannot set" holds only by absence (no AI module is built) and no actor-kind guard exists on `SetPackFlagAsync`; D30 forbids an AI path to protected attributes, so the guard is added now.

## Design

No schema change.

- `ProtectedAttributeGuard.EnsurePerson(actor)`: refuses any actor kind other than a person (a service account or API key, a system actor, an import job, a sync job, a rule, an AI actor, and any kind added later). Table-driven over the `ActorKind` enum so a new kind is refused by default (RS: identity, roles). Called first in `SetPackFlagAsync` and `ClearPackFlagAsync` (and, from PEN-40, the location flag methods). Refusal: 403 `protected_attribute_person_only` "Pack flags can only be set or cleared by a person." The refusal is audited by the refusal-audit path as `assets.packflag.refused` (actor kind and flag code in the new value) and no row changes.
- The existing pack-on rule stays: with the pack off for the asset's site the answer is the existing 422 "This flag's pack is not switched on for this site." Existing flags stay when a pack is switched off (shown as "pack off"), and may be cleared by a person.
- Pack content: flag definitions arrive through the pack content loader when the pack is switched on (D1); tests use fixture pack `test_pack` with flags named by the fixture, never shipped definitions.
- Structural test: the only code that inserts or updates `app.asset_pack_flag` (and, with PEN-40, `app.location_pack_flag`) is the guarded service methods; a source scan fails when another writer appears (for example an import template column or a rule action).
- Existing audit events kept: `asset.pack_flag_set`, `asset.pack_flag_cleared`. New event (three segments, module Events class and event catalog): `assets.packflag.refused`. Retention: the existing record type for `asset_pack_flag` (system-seed.json:153).
- Permission area.verb: unchanged (asset flag routes, AssetEndpoints.cs:53-55). Screens: none new.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: a life-safety or lockout-required flag decides whether a permit or a lock is demanded; if a script or a model can set it, nobody can trust the list.
- Priya Nair [SME]: an API key that can flip a safety flag is the same hole as an import column; the guard should refuse by actor kind, not by a list of known bad actors.

## Acceptance

### PEN-39-AC1: Set by a person when the pack is on

- **Given** fixture pack test_pack switched on at site Houma on 2026-11-02 and a person with the flag permission
- **When** they set flag "life_safety" on asset "Press 4" at Houma on 2026-12-03
- **Then** the flag is live, `asset.pack_flag_set` is written in the same transaction (a forced audit failure leaves no flag row), and with the pack switched off at site Raceland the same call answers 422 "This flag's pack is not switched on for this site."

### PEN-39-AC2: Non-person actors refused (negative)

- **Given** an API key of a service account, a system actor, an import job actor and an AI actor double, each holding the flag permission, and each other `ActorKind` value in a table-driven test
- **When** each calls set and clear for "life_safety" on "Press 4"
- **Then** every one answers 403 `protected_attribute_person_only` "Pack flags can only be set or cleared by a person.", no flag row changes, and `assets.packflag.refused` is written naming the actor kind; an asset import file with a `life_safety` column is refused as an unknown column

### PEN-39-AC3: Idempotency and re-set

- **Given** "life_safety" live on "Press 4"
- **When** a person sets it a second time, then clears it, then sets it again
- **Then** the second set answers 409 (the unique live index `uq_asset_pack_flag_live` is the guard; the existing answer is verified and, if it is a 500, fixed), the clear stamps `cleared_at` and writes `asset.pack_flag_cleared`, and the third creates a new live row

### PEN-39-AC4: No other writer exists

- **Given** the source tree
- **When** the structural test scans for writers of `asset_pack_flag` and `location_pack_flag`
- **Then** only the guarded service methods write them, and the test fails with the file named when another is added

### PEN-39-AC5: Tenant isolation with a negative control

- **Given** organization A's asset id and organization B's person with the flag permission
- **When** B calls `POST /assets/{id}/flags` for A's asset
- **Then** the answer is 404 with the unknown-id body and no row appears in A (negative control: A's person succeeds; an out-of-site person gets the same 404)

## Open questions

- SAF-39b: ruling requested on the `safety_critical` import column versus AST-08 and AST-11. Not changed here; reported.

## Resolution (Run 9 R4)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 971dbe3 (QA, before the code; K624 amendment); code 6fe4849 (M097 and the R4 services, screens, QA repairs K624 ext, K639, K640), 2ac452f (X-Client-Operation-Id from the R4 screens, scope names, K641), 68d7aef (GET /visibility-rules/{id}).
- Suites: unit 2211/2211; structural full 1382/1386 then the 4 fixed (slice 653/653, R4 slice 85/85); integration Run9 760/760, R4 set 149/149 and 138/138 after the E2E fixes, Identity|Qualification 211/211, Assets 131/131, Imports 171/171, WorkOrders 419/419, Grants 171/171, Provisioning 30/30, Scheduling|Readiness 33/33, Isolation 1405/1406 then R9-F1 fixed at cause (K639, 11/11 with the document picker); frontend unit 1950/1950; ng build initial 598.32 kB of 600 kB; E2E run9-r4 first pass 1/3 (two product gaps: missing operation ids, scope names; then a missing GET route) then 3/3 three times, route sweep 2/2 (staff 101/109, operator 10/11, 0 errors), run9-r1..r3 + locations-r4 + assets-r4 15/15; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. People, access, external accounts and visibility are RS for Owner (Gate 5: K526-K531, K625-K641). The orchestrator closes after merge.
