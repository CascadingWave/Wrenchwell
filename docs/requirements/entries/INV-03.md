---
id: INV-03
title: "Suitability flag by asset class"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-03; Runs/Run5/work/grounding_B.md row INV-03; Architecture Addendum Run 5 D8; REG 1910.119(j)(6)(iii); SME:WF"
parent: "INV-03 (Module D, Should, 1a-S). Evidence REG 1910.119(j)(6)(iii); SME:WF. Round R2."
decisions: ["Addendum D8", "Addendum D23", "DD6", "ruling P3 (pack content later)"]
owner-overlap: "INV-02 (approved alternate does not override suitability), INV-17 (unreviewed part on a critical asset), AST-10/11/12 (criticality, safety-critical, process-critical pack flag), WOM-21 and INV-15 (issue path)"
screens: ["scr-prt-form", "scr-prt-detail", "scr-wo-parts-panel"]
components: ["part-suitability-section"]
---

# INV-03 - Suitability flag by asset class

## Requirement

Full source text (Module D, controlling): "**Suitability flag by asset class**: a part may be used only on classes it is approved for; substituting an unapproved part on process-critical equipment needs a recorded approval."

Source: REG 1910.119(j)(6)(iii); SME:WF. Open: DD6 (approved); pack. Priority Should (phase 1a-S), slice S4, round R2.

Screens: scr-prt-form (suitability section: asset class list with suitable yes or no), scr-prt-detail (read view), scr-wo-parts-panel (the refusal and its reason). Permission area: inventory (edit to set; issue path through work_orders.execute).

Design (Addendum D8): table `part_class_suitability` (org_id, id, part_id, asset_class_id, suitable bool). A part with ANY suitability row may be used only on the classes listed as suitable; a part with no rows is unrestricted. Core provides the check; pack content (which classes, which assets are process-critical, AST-12) arrives with the Safety pack (Run 12; ruling P3 stays). The regulation is a hook and a record-keeping aid: this build makes no compliance claim and offers no legal sign-off.

Reuse status:
- NET-NEW: `part_class_suitability` and the suitability check service in `Wrenchwell.Modules.Inventory`. Grounded by search for suitab, asset_class on parts: none found [V grounding_A section 1.3].
- REUSE: `app.asset_class` and the asset class id on `app.asset` (`M008_AssetCore.generated.sql`; Assets.Contracts is the only allowed read path, ModuleReferenceTests holds) [V grounding_A section 2.14]; the override mechanism of D8/D11 (`inventory.override`, sensitive) shared with INV-02; `IAuditWriter` same-unit rule.
- The "process-critical" flag is an AST-12 pack attribute. Whether a core attribute exists on disk to read is [U]; lean: the core check reads the flag through Assets.Contracts when present and treats absent as false, and the Developer records the finding in the status file.

Audit events (registry): `inventory.suitability.set`, `inventory.suitability.cleared`; at refusal no event (the refusal is a 409/403 response); at an override `inventory.stock.override` with kind `unapproved_substitute` and the asset's process-critical flag in the payload.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert [SME]: she wants a suitability flag by asset class and a block on substituting an unapproved part for process-critical equipment [V persona, regulation grounding 2026-10-30].
- Walter Fontaine [SME]: the check must also run on the scan path, not only on a typed pick: approval bypass at issue by scan is the failure mode [V grounding_B row INV-03].
- Anil Raman [SME]: a class change after suitability was set must take effect on the next issue; history on issued lines does not move [INF].
- Whether suitability inherits down an asset class tree is [U] (the class tree shape was not read this session); lean (orchestrator default, to confirm): exact class match, plus ancestors if the class tree exists and the Developer finds it on disk.
- Override of a refusal: lean NONE. A part marked not suitable for a class is refused for that class with no override in this build; only the INV-02 unapproved-substitute path has an override (a different rule) [INF; conservative].

## Acceptance

### INV-03-AC1: Set suitability (happy path)

- **Given** a part and a user with inventory.edit (all-sites grant)
- **When** they set the part suitable for class "Centrifugal pump" and not suitable for "Boiler"
- **Then** both rows are saved, the part detail shows them, and `inventory.suitability.set` is audited with the part and class ids

### INV-03-AC2: Unlisted class is refused at reserve and at issue (negative)

- **Given** a part with suitability rows that list only "Centrifugal pump", and a work order line on an asset of class "Air compressor"
- **When** a user tries to reserve it at planning and, separately, to issue it by typed number and by scan
- **Then** each is refused with the reason "Not approved for class Air compressor", no reservation and no ledger row are written, and the response names the part and the class

### INV-03-AC3: No rows means unrestricted

- **Given** a part with no suitability rows
- **When** it is reserved and issued on assets of any class
- **Then** it succeeds, and the part detail reads "Any class"

### INV-03-AC4: Explicit not-suitable is refused

- **Given** a part marked not suitable for class "Boiler"
- **When** it is issued to a line on a boiler
- **Then** it is refused with the same reason, whether or not any other row exists

### INV-03-AC5: Class change takes effect (edge)

- **Given** a part suitable for class X, an asset reclassified from X to Y after an earlier issue
- **When** the next issue to that asset is attempted
- **Then** it is refused for class Y, and the earlier issued line is untouched

### INV-03-AC6: Substituting an unapproved part on a process-critical asset needs a recorded approval

- **Given** an asset flagged process-critical (if the pack flag is present) and a line planned for part A
- **When** a technician without inventory.override tries to issue an unapproved substitute B, and then a Supervisor with inventory.override issues it with a reason
- **Then** the first is refused with `override_required`; the second succeeds only if B is suitable for the class, and `inventory.stock.override` records the reason, the approver and that the asset is process-critical

### INV-03-AC7: An approved alternate does not bypass suitability

- **Given** an approved alternate B that is not suitable for the asset's class
- **When** B is issued, with or without override
- **Then** it is refused for suitability

### INV-03-AC8: Clearing suitability

- **Given** a part with rows
- **When** a user clears all rows
- **Then** the part becomes unrestricted, `inventory.suitability.cleared` is audited, and lines already issued are unchanged

### INV-03-AC9: Cross-tenant and permission (negative)

- **Given** an auditor and a user of organization B
- **When** the auditor tries to set a row and B requests an A part's suitability
- **Then** 403 and 404 respectively, and the same 404 body as a missing record

## Out of scope here

The Safety pack content (which classes are process-critical, AST-12 flag values; Run 12); a legal claim of compliance with the cited regulation; fleet suitability reuse (FLT-61); suitability by individual asset or by model rather than class.

## Open questions

- Inheritance down an asset class tree: lean exact class plus ancestors if the tree exists.
- Whether the process-critical flag exists in the core asset today: the Developer records the finding.

## Test notes

unit: check function matrix (no rows, listed, unlisted, explicit no). integration: reserve, typed issue and scan issue all refuse; class change after set; tenant isolation class. structural: audit names registered. E2E: set on scr-prt-form, refusal text on scr-wo-parts-panel.

## Closure

Resolved in Run 5 R2: suitability by asset class with the parent-class rule (the nearest class with a row decides; a part with no rows fits every class), checked when a catalogue line is added, reserved, issued, substituted and when a review links a line (422 part_not_suitable_for_class naming the asset). Evidence: R2CatalogueTests, R2PartLineTests. Disposition: resolved, verified by integration tests.
