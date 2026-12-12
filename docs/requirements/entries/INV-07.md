---
id: INV-07
title: "Part criticality derived from the bill of materials"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Runs/Run5/work/grounding_B.md section 1 row INV-07 and ambiguity A2; grounding_A.md sections 1.2, 2.5 and Assets contracts; docs/requirements/modules/cmms-business-requirements-D-parts-inventory-purchasing.md (INV-07); Addendum Run 5 D7, D19"
parent: "INV-07 (Module D). Round R1. Evidence SME:GH, AR; PR03 3.1."
decisions: ["Addendum D7", "Addendum D19", "Addendum D26", "A2", "RS (audit of override)"]
owner-overlap: "INV-06 bill of materials (the source), AST-10 criticality, AST-11 safety-critical, AST-12 process-critical (pack flag, never changed here), INV-28 count tier (R4, a separate band defaulting from this), INV-01 part list column"
screens: ["scr-prt-detail", "scr-prt-form", "scr-prt-list"]
components: ["derived criticality display with source assets", "criticality override control with reason", "criticality column and filter in the part list"]
---

# INV-07 - Part criticality derived from the bill of materials

## Requirement

Full source text: "**Part criticality** drives stocking and the count tier (INV-28). It is **derived from the assets in the part's bill of materials** (the highest asset criticality, AST-10, and safety-critical if any linked asset is flagged, AST-11), with a recorded manual override; it is not a second, independent criticality scale (PR03 3.1)."

Module D controls over the shorter phase-assignment text ("A, B, C" set directly; A2): criticality is derived, the override is recorded, and the count tier (INV-28, R4) is a separate band.

Screens: scr-prt-detail (derived criticality with the assets that determine it, the safety-critical indicator, the override and its reason), scr-prt-form (the override control; no free choice of a scale), scr-prt-list (criticality column and filter). Permission area: inventory (view; edit to set or clear an override).

REUSE (confirmed paths, grounding_A): asset criticality levels and labels in `backend/src/Wrenchwell.Modules.Assets.Contracts/AssetContracts.cs` (`CriticalityLevelId`, `CriticalityLabel`, `CriticalityLevels`); AST-11 safety-critical as an asset flag (grounded by search: criticality and safety terms in Assets.Contracts; exact flag name to be confirmed from the asset entity); the bill of materials from INV-06 (`asset_bom_line`); `IAuditWriter`; rule data for the mapping to the count-tier bands. NET-NEW: the derivation query or view over linked bill lines (read at query time, nothing stored, so it cannot go stale), the override fields on the part (override level, reason, set by, set at), event `inventory.part.criticality_overridden`, the display and filter. Part criticality uses the asset criticality levels directly (it is not a second scale); the A, B, C bands of the count tier (INV-28) are mapped from the levels by rank in rule data, an orchestrator default to confirm [U].

Decision (D7): effective part criticality = the manual override if one is set, otherwise the highest criticality level among Active assets whose bill of materials lists the part (retired assets and Retired-part lines do not count). Safety-critical is derived: true if any such asset is flagged safety-critical; it is a read-only indicator and is NEVER set by the override (a protected attribute; AI never changes it). A part with no bill of materials link has no derived criticality ("Not derived: not on any bill of materials") and its count-tier default is C (D7, A2). The override needs a non-empty reason, records who and when, and keeps showing the derived value beside it; clearing the override returns to derived. Because the derived value is computed at read time, a change to a bill line or to an asset's criticality is reflected immediately without a stale copy; the audit event is written only for the override, not for derivation [INF].

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Storeroom defaults are "orchestrator default, to confirm with a practitioner". Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: criticality drives how much to stock and how often to count, so it must come from the equipment the part serves, not from a second opinion typed into the part [V Module D PR03 3.1].
- Anil Raman [SME]: a part is as critical as the most critical asset it keeps running [INF].
- Walter Fontaine [SME]: "criticality" and "safety-critical" are separate and neither implies the other (Module A safety precedence); the part shows both and the override changes only the first [V grounding_B1 constraints].
- Failure modes [V grounding_B1]: derived value goes stale when the bill or an asset's criticality changes (computed at read time avoids it); override without a reason; part with no bill link.
- Asset criticality is effective-dated (AST-10) [V grounding_B1]: the part uses the value in force now; work records keep their own snapshots and are untouched.
- Level ranking [U]: the asset criticality list is an organisation list with levels; "highest" means the level the list ranks highest. The Developer reads the rank from the list order or a rank field in `Assets.Contracts` [U].
- Roles, audit and tenant isolation: RS.

## Acceptance

### INV-07-AC1: Derived from the highest asset criticality

- **Given** a part on the bills of materials of an asset at the lowest level and an asset at the highest level
- **When** a user opens scr-prt-detail
- **Then** the part shows the highest level with the determining asset(s) listed, labelled "Derived", and no free-choice scale is offered

### INV-07-AC2: Safety-critical indicator

- **Given** a linked asset flagged safety-critical (AST-11) and another not flagged
- **When** the part is opened
- **Then** the part shows "Safety-critical (from asset ...)" as a read-only indicator, and removing the flagged asset's link or flagging off the asset clears it

### INV-07-AC3: Recompute when the bill or asset changes

- **Given** a part derived at level L1
- **When** a bill line is linked to a higher-criticality asset, and later that asset's criticality is lowered
- **Then** the displayed derived level follows each change on the next read with no job and no stale copy, and a retired asset or a Retired-part line stops contributing

### INV-07-AC4: No bill of materials, default band

- **Given** a part that is on no bill of materials
- **When** it is opened
- **Then** criticality reads "Not derived: not on any bill of materials", the part is not shown as safety-critical, and its default count tier is C (consumed by INV-28 in R4)

### INV-07-AC5: Manual override with reason

- **Given** a user with inventory.edit and a derived level
- **When** they set an override level with the reason "single supplier, long lead"
- **Then** the effective criticality is the override, the detail shows the derived value beside it, the reason, who and when, and `inventory.part.criticality_overridden` is audited with the old effective value, the new value, the derived value and the reason

### INV-07-AC6: Override without a reason refused (negative)

- **Given** the override control
- **When** a user saves an override with an empty or whitespace reason
- **Then** 422 with an inline error on the reason, and the override is not stored

### INV-07-AC7: Override never sets safety-critical (negative)

- **Given** an override on a part whose assets are not safety-critical
- **When** the part is read through the API and the UI
- **Then** the safety-critical indicator is unchanged by the override and no request field can set it

### INV-07-AC8: Clear the override

- **Given** a part with an override
- **When** a user with inventory.edit clears it with a reason
- **Then** the effective value returns to derived, the clearing is audited in the same event name with the cleared flag, and the earlier override remains in the audit trail

### INV-07-AC9: List column and filter

- **Given** parts at several levels, some overridden and some not derived
- **When** the user filters scr-prt-list by criticality level and by "Safety-critical"
- **Then** the list uses the effective value (override or derived) for filter and sort, shows an override marker, and counts only assets at sites the caller can see for the derivation display (the effective level itself is global)

### INV-07-AC10: AI and automatic writers (negative)

- **Given** the part criticality override endpoint
- **When** a call is made by an actor of kind rule, system, import or any AI path
- **Then** it is refused (only a human user with inventory.edit can set an override), and no AI actor kind exists in the schema for it

### INV-07-AC11: Permission and isolation (negative)

- **Given** a user with inventory.view only, and a user of another organisation
- **When** the first posts an override, and the second requests the part's criticality
- **Then** 403 for the first; 404 with the same body as a missing record for the second; an owner-context negative control proves the isolation test is not blind

### INV-07-AC12: Idempotent retry

- **Given** an override with `X-Client-Operation-Id` K
- **When** it is retried
- **Then** one override and one audit event exist

### INV-07-AC13: Phone

- **Given** a 320 px viewport
- **When** a storeroom user opens a part
- **Then** the criticality block and its source assets stack legibly and the override control is usable without horizontal scroll

## Out of scope here

The count tier and its schedule (INV-28, R4: this row supplies the default only); setting AST-10, AST-11 or AST-12 values; pack flag content (process-critical, Module F); stocking recommendations from criticality; any AI suggestion of criticality (AI never changes it, PR03 7.9).

## Open questions

- Mapping of asset criticality levels to the A, B, C count-tier bands: an orchestrator default in rule data, to confirm.
- Whether the override level is chosen from the asset criticality list (lean yes).

## Test notes

unit: derivation function (highest level, safety flag, no bill, retired exclusions, override precedence). structural: no stored derived column, override requires reason CHECK, no AI path. integration (`Run5/`): derivation against fixture assets and bills, recompute on change, override set and clear with audit, 403 and 404, idempotent retry. isolation: override columns covered by the part isolation class. frontend vitest: criticality block and override dialog. E2E `run5-r1.spec.ts` desktop and `@phone`.

## Closure

Resolved in Run 5 R1 (commit ce3c93f and the R1b commit): criticality A/B/C derived from the bill of materials (asset safety_critical or criticality rank 1 = A, rank 2 = B, else and no BOM = C; rule set inventory.count_tier, orchestrator default to confirm), recomputed on link/unlink, manual override with reason audited (inventory.part.criticality_overridden), count tier a separate band. Evidence: R1BomCriticalityTests, R1PartsTests, run5-r1 E2E. Disposition: resolved, verified by automated integration tests; INV-07-AC3 (recompute when an asset criticality changes) waits for the daily sweep in R4 hardening.
