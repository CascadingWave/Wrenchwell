---
id: FDA-06
title: "Food-contact flag is a protected attribute"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R5"
status: Resolved
source: "F2 file row FDA-06 (F2.2); grounding G4 (FDA-06); Addendum PD22"
tag: PARTIAL
decisions: ["PD22", "PD1 (no approval queue: refusal with audit)", "RR2", "HR18", "DI2", "AST-11"]
owner-overlap: "FDA-05 (the flag), FDA-56 (R8 automation limits test over all actor types), FDA-41 (R7 drafts)"
screens: ["assets/:id (flags)", "notifications"]
components: ["AssetService.GuardFlagAsync (existing)", "IAssetFlagObserver (Assets.Contracts)", "Food module FoodFlagChangedObserver", "notification type food_flag_changed_open_work", "role template food_safety", "IAudienceNotifier"]
---

# FDA-06 - Food-contact flag is a protected attribute

## Requirement

**Food-contact flag is a protected attribute.** CSV import, bulk edit, rules and AI cannot set or change it without the approval path. Every change is audited with actor type and reason; a change to "food-contact surface" on an asset with open work orders notifies the food safety role. Acceptance (F2): an import row that changes the flag is held for approval; the audit row shows the actor type. Priority: Must (Pack-1).

## Grounding

Tag: PARTIAL. Two F2 premises are corrected. Source: G4 FDA-06, re-verified.

- Set, clear and bulk are person-only always: `GuardFlagAsync` then `ProtectedAttributeGuard.EnsurePerson` (`Assets/AssetService.cs:451-454,501-502,525-532`); the refusal is audited `assets.packflag.refused` with actor kind and source in its own unit; bulk `Assets/PackFlagBulk.cs:36-44` writes one refusal row and answers 403 `regulated_action_person_only`; a foreign asset is the 404 before any refusal detail (:528).
- An import never sets or clears a flag (`Assets/AssetImportTemplates.cs:39-40`, per grounding, not re-read).
- No approval queue exists anywhere; F2 "held for approval" is implemented as refusal (PD1 premise, RR2). F2 "in-app and email" is stale: delivery is in-app, email and push (Run 8), no SMS (D8).
- No notice on a flag change exists (`AssetService.cs:480-496` shows only the data-quality hook and the Safety PM-basis notice). Role delivery exists: `IAudienceNotifier` (`Notifications.Contracts/NotificationContracts.cs:150-166`).

## Design

- Protection is data and already built (`protected true`); R5 adds no new guard.
- `IAssetFlagObserver.OnFlagChangedAsync(assetId, siteId, flagCode, set, ct)` in `Assets.Contracts`, called after a successful set or clear in the same unit of work; failure swallowed and logged (D4).
- Food observer: for `food.food_contact_surface` set true on an asset with at least one open work order, `SendAsync("food_flag_changed_open_work", ..., dedupeKey = flag assignment id)` to the `food_safety` audience (else site Administrators); text states the fact "food-contact surface flag set on asset X; N open work orders" only; never says anything about product. A refused attempt is audited, never noticed. Audit `food.flag.change_noticed`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Food safety lens (Walter Fontaine persona): the flag drives what the plant cleans and releases, so a quiet change by a machine would be the worst case [SME]. Planner lens (Marcus Delacroix persona): a notice at every change would be noise; only the move to food-contact surface on an asset with open work matters [SME].

## Acceptance

### FDA-06-AC1: non-person actors are refused with one audited row each (negative)
- **Given** an import batch with a flag column, an automation rule, a sync caller, an API key and an AI caller, each acting for Alpha on FP-12
- **When** each tries to set `food.food_contact_surface`, and a rule tries a bulk set
- **Then** every call is refused (403 `regulated_action_person_only`), exactly one `assets.packflag.refused` row names the actor kind and source in its own transaction, the import ignores the column with a header warning, no flag changes, and no approval queue entry exists

### FDA-06-AC2: a person's change is audited with actor, old and new, reason
- **Given** FP-12 with no flag and Priya Nair with `assets.edit`
- **When** Priya sets `food.food_contact_surface` with the reason "Product path"
- **Then** `asset.pack_flag_set` carries the flag, the reason, the actor kind `user` and the site, and the bulk route with a reason of 3 to 1000 behaves the same for 200 assets at most

### FDA-06-AC3: the role is noticed only for the food-contact value on an asset with open work
- **Given** FP-12 has two open work orders, asset FP-13 has none, and a food safety role holder Amara Okafor at Plant 1
- **When** Priya sets `food.food_contact_surface` on FP-12, then on FP-13, then `food.food_area_no_contact` on FP-14 (open work)
- **Then** Amara gets one in-app and email notice naming FP-12 and "2 open work orders", FP-13 and FP-14 send nothing, and with no role holder the notice goes to the site Administrators

### FDA-06-AC4: replay sends one notice (concurrency)
- **Given** the set of AC3 sent with operation id OP-61 and replayed four times, two at the same instant
- **When** the calls run
- **Then** one flag assignment, one audit row and one notice exist (dedupe key the assignment id)

### FDA-06-AC5: tenant isolation with a control
- **Given** Alpha's FP-12, Nadia Cole (Bravo administrator) and Ravi Menon scoped to Plant 2
- **When** each sets or clears the flag and each reads Amara's notice
- **Then** set and clear answer 404 with the same body, no notice reaches Bravo, and the refusal rows of Alpha are not visible to Bravo; control: Priya at Plant 1, 200

## Resolution (Run 15 R5)
Resolved in the Run 15 R5 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R5 STOP IDLE); evidence: tests FDA06_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
