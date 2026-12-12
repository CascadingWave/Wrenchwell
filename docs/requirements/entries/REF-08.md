---
id: REF-08
title: "Protected attributes: person only; refusal and audit, no approval queue"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R1"
status: Resolved
source: "F5 file row REF-08 (AST-08; AST-11; PMS-13; PR03 3.5, 7.9; AIF-05; SME:CL, WF); grounding G1 (REF-08); Run 14 Addendum RR2, RR29"
tag: REUSE
decisions: ["RR2", "RR27", "RR29", "FL3", "S27", "DI4"]
owner-overlap: "REF-03 to REF-06 (the protected attributes), REF-69 (R7: imported history uses a staging table, the guard is not relaxed), REF-70 (R7: AI limits, structural), REF-73 (R7: permissions), PLT-58 (rules cannot sign or close)"
screens: ["Appliance (protected value dialogs show the person-only note)"]
components: ["ProtectedAttributeGuard (as built)", "ClassPackRules.EnsurePersonAsync", "pack_config.protected_fields", "attribute_definitions protected: true", "RegulatedActorGuard (transactions)", "tests only for the five source paths"]
---

# REF-08 - Protected attributes: person only; refusal and audit, no approval queue

## Requirement

**Protected attributes.** Rule set, covered status, category, GWP, full charge, thresholds and method are protected: CSV import, bulk edit, rules and API keys cannot change them without the approval path (as AST-11 and PMS-13 do), every change records actor type, and **AI never changes them** (PR03 7.9).

Priority (F5 file): Must (Pack-1)

Source (F5 file): AST-08; AST-11; PMS-13; PR03 3.5, 7.9; AIF-05; SME:CL, WF

Open question (F5 file): none

Acceptance (F5 file): an import row that changes a full charge stops at an approval queue; an AI call to edit a category is refused and logged.

DEVIATION (Addendum RR2, a ruling for Owner): there is no approval queue. The built guard REFUSES every non-person path with an audited refusal; a person changes a protected attribute directly, with a reason, audited. The F5 words "stops at an approval queue" are read as "is refused and audited".

## Grounding

Tag: REUSE (guard) with one wording difference to F5.
- Guard: `SharedKernel/ProtectedAttributeGuard.cs:9-36` (`Allowed = [ActorKind.User]`; `IsAllowed(kind, source)` also refuses a person acting through import, rule, sync, AI or system; code `protected_attribute_person_only`). Applied to attribute writes (`Assets/AttributeValues.cs:80, 277`; the attribute service answers `attribute_protected_actor` for a non-person kind before the class check), asset create (`AssetService.cs:154-157`, passes `import is not null`), asset update (`:304, 310` with a 10 to 500 character reason for non-attribute protected fields, `ClassPackRules.RequireReason`), batch (`VehicleAttributeBatch.cs:27`), flags and locations. The refusal is audited in its OWN unit: `assets.protectedfield.refused` (field, actor kind, source or route; `ClassPackRules.cs:119-133`; `Assets.Contracts/ClassPackConfigContracts.cs:230`); a change writes `assets.protectedfield.changed` (`:229`). Data-driven: `pack_config.protected_fields` accepts `class`, `safety_critical`, `disposal`, `flag:<code>`, `attribute:<code>`.
- The attribute-level check runs on `d.Protected`; the SOURCE check (import, rule, sync as a person) runs only when the attribute is ALSO in the class `protected_fields` (`AttributeValues.cs:84-85`, `ClassPackRules.cs:119-133`). Every REF protected attribute needs BOTH marks (F5-REF-03-3, F5-REF-08-2).
- No AI module exists in `backend/src` (no `Modules.Ai`), so "AI never changes them" is enforced by the actor-kind guard and tested with an AI or service actor kind (Run 12 S27 pattern).
- No asset bulk-edit service exists (only `AssetDisposal.cs` matches bulk); import create passes the import flag to the guard.
- F5-REF-08-3: weight thresholds and applicability dates are rule values of pack-owned rule sets (`org_id` null): the rule-set freeze trigger and the absent tenant write path protect them; calc parameter sets use the approval policy (M084). "Covered status" is the rule set choice plus the advisory (no separate attribute; R1 open question Q-R1-2).

## Design

- Content only plus tests: `protected: true` on every R1 attribute (`ref_rule_set`, `ref_category`, `ref_refrigerant_type`, `ref_substance_class`, `ref_gwp`, `ref_gwp_source`, `ref_excluded_subsector`, `ref_full_charge`, `ref_charge_method`, `ref_charge_range_low`, `ref_charge_range_high`) AND each in `pack_config.protected_fields` as `attribute:<code>`; `class` is protected too. A structural test reads the pack file and fails when a protected attribute lacks either mark.
- The class verb `edit_protected` (`refrigerant.administer`, spec 2.6) is checked after the person check, so a machine client always learns why first.
- Source paths tested (each one refusal row, own unit, survives a rolled-back request): an import row changing `ref_full_charge`; a rule action `set_field` on `ref_category`; an API key (service account) posting an attribute; a sync replay naming itself `sync`; an AI actor kind. Person changes write `records.attribute.changed` or `.corrected` and `assets.protectedfield.changed` with actor kind and source.
- Thresholds: a test attempts to insert or update a pack-owned `rules.rule_value` as `ww_app` and through an API key route; refused by grants and the freeze trigger.
- Audit: reused `assets.protectedfield.refused` and `.changed`, `records.attribute.changed`. No new event. Retention: audit rows as built.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a manager asks IT to change a full charge "to make the rate come out right"; the audit trail must name the actor and the reason, and a non-person must never be able to do it [INF].
- Priya Nair [SME]: refuse and record; a queue invites an approver to click through [INF].

## Acceptance

### REF-08-AC1: an import row cannot change a full charge (source acceptance, read as refusal)
- **Given** Alpha appliance "RTU-4 circuit A" with `ref_full_charge` 100 from 2027-01-01 and an import batch whose row sets the charge to 120
- **When** the batch is committed by Ines Okafor's import
- **Then** the row fails with 403 `protected_attribute_person_only` ("Full charge of a refrigerant appliance cannot change by import"), one `assets.protectedfield.refused` row exists (field `ref_full_charge`, actor kind, source `import_batch`) written in its own unit, the charge is still 100 and no history row was added; there is no approval queue item

### REF-08-AC2: AI, rule, API key and sync paths are refused and logged
- **Given** an AI actor kind, a rule with action `set_field` on `ref_category`, a service-account API key and a request naming source `sync`, each aimed at `ref_category` or `ref_rule_set` of the same appliance
- **When** each attempts the write
- **Then** each is refused 403 (`protected_attribute_person_only` or `attribute_protected_actor`), exactly one `assets.protectedfield.refused` row per attempt carries the actor kind and source, nothing is written to `attribute_value_history`, and the value read afterwards is unchanged

### REF-08-AC3: a person changes a protected value with a reason; actor type is recorded
- **Given** Dana Whitfield holding `refrigerant.administer` at Plant 1
- **When** she posts a `changed` value of `ref_category` with the reason "Reclassified after the site survey", and a Technician (view and create) posts the same
- **Then** Dana's write stores the row and writes `records.attribute.changed` and `assets.protectedfield.changed` with actor kind human, source ui, the reason and the old and new value; the Technician is 403 naming `refrigerant.administer` and writes nothing

### REF-08-AC4: both marks are required (structural)
- **Given** the shipped pack file and a planted copy where `ref_full_charge` is `protected: true` but missing from `protected_fields`
- **When** the structural test and then an import-as-person test run on the planted copy
- **Then** the test fails the planted file (one mark missing) and passes the shipped file; on the planted copy an import row acting as a person would pass the source check, which is why the second mark is mandatory

### REF-08-AC5: thresholds and content cannot be changed by a tenant path (negative)
- **Given** the pack-owned rule set `refrigerant.rule.84_106.applicability` and a tenant API key
- **When** the key calls any rules or settings route naming that set, and a `ww_app` connection runs UPDATE and INSERT on its values
- **Then** every route answers 403 or 404 and the database refuses the statements (grants and the freeze trigger); the advisory still reads the same threshold; one refusal row is written where a route reaches the guard

### REF-08-AC6: isolation, replay and concurrency
- **Given** a Bravo administrator, Dana, and a refused import row replayed five times
- **When** Bravo posts a protected attribute for the Alpha appliance id, the refused import is retried five times, and two persons post the same `changed` value from one date at once
- **Then** Bravo gets 404 (same body as an unknown id); the five retries each write one refusal row (a refusal is an event, not a state) and never a value; one concurrent write wins and the other is 409 `attribute_effective_date_taken`; negative controls NC1 (Dana writes, 200) and NC2 (a Bravo administrator writes a Bravo appliance, 200)

## Deferred

The import of history (REF-69) goes through a staging table with person-only acceptance (R7, RR26); the structural proof that AI features are not built and AI draft buttons are hidden is R7 (REF-70); the permission matrix for the pack (REF-73) is completed in R7 from the skeleton of this round.
