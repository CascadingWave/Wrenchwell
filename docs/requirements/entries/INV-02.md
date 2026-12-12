---
id: INV-02
title: "Alternates and substitutes with an approval flag"
module: "Parts, inventory and purchasing (INV)"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-07
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md row INV-02; Runs/Run5/work/grounding_B.md row INV-02 and A-table; Architecture Addendum Run 5 D8"
parent: "INV-02 (Module D, Should, 1a-S). Evidence SME:GH. Round R2."
decisions: ["Addendum D8", "Addendum D23", "DD6", "RS2-class (roles): approval verb"]
owner-overlap: "INV-03 (suitability wins over an approved alternate), INV-15 and WOM-21 (substitution at issue), INV-17 (unreviewed part), INV-01 (part master, R1)"
screens: ["scr-prt-form", "scr-prt-detail", "scr-wo-parts-panel"]
components: ["part-alternates-section", "substitute-picker"]
---

# INV-02 - Alternates and substitutes with an approval flag

## Requirement

Full source text (Module D, controlling): "**Alternates and substitutes** per part, with an approval flag."

Source: SME:GH. Open question in Module D: DD6 (approved 2026-10-30). Priority Should (phase 1a-S), slice S4, round R2.

Screens: scr-prt-form (alternates section: add, set direction, approve, remove), scr-prt-detail (alternates read view with approval state), scr-wo-parts-panel (the substitute picker at issue offers APPROVED alternates only). Permission area: inventory (view, edit; issue for the issue path).

Design (Addendum D8): table `part_alternate` (org_id, id, part_id, alternate_part_id, direction one_way | both, approved bool, approved_by, approved_at, note). An unapproved alternate is never offered at issue. Issuing an alternate against a line records the substitution (line `substituted_for_part_id`, D12); when the pair is not approved the issue needs `inventory.override` with a reason (D8, D23; sensitive action). The alternate and its part share the same base unit (a pair with different base units is refused at add; a ratio is out of scope) [INF].

Reuse status:
- NET-NEW: `part_alternate` and its service in `Wrenchwell.Modules.Inventory` (D1). Grounded by search for part master, part_id, item_ref, alternate, substitute: no alternate or substitute structure exists [V grounding_A section 1.3].
- REUSE: `IAuditWriter` in the same unit of work (`Modules.Audit.Contracts/AuditContracts.cs:7`); tenant table pattern (composite PK (org_id,id) UUIDv7, FORCE RLS, `ww_tenant_isolation`, SELECT/INSERT/UPDATE grants, `tg_bump_row_version`, `tg_reject_delete`; M039:242-246 is the template) [V grounding_A section 2.2]; the issue path in `PartLineService` (`Modules.Work/WorkOrderPartLines.cs`) which Run 5 extends with the substitution rule (D12, D18).

Audit events (registry): `inventory.alternate.added`, `inventory.alternate.approved`, `inventory.alternate.removed`; at issue `workorders.partline.substituted` and, for an unapproved pair, `inventory.stock.substituted` with the reason (amendment A1; unapproved substitute issued under `inventory.override`).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Every storeroom default here is "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: a substitute is a stock event, not a note: the issued part, the part it replaced, and who approved the pairing must all be on the record, and the reservation on the original must not stay behind [V grounding_B row INV-02 failure modes].
- Gwendolyn Hebert [SME]: one-way versus two-way matters: a stronger bearing may replace a weaker one but not the reverse. Direction is data on the pair, never inferred [V grounding_B].
- Walter Fontaine [SME]: an alternate that is approved but not suitable for the asset class is still refused; INV-03 wins [V grounding_B xrefs; DD6].
- Rosalie Thibodeaux [SME]: at the shelf the technician sees only approved alternates by name and bin, no menu of unapproved ones to argue with [INF].
- Whether approving an alternate needs a person other than the one who added it is [U]; lean (orchestrator default, to confirm): approval needs `inventory.edit`, is recorded with who and when, and is audited; no second-person rule in this build.
- Substitution chains (A replaces B, B replaces C, so A replaces C) are not inferred: only listed pairs count [INF; the circular-substitution failure mode in grounding_B].

## Acceptance

### INV-02-AC1: Add an alternate and approve it (happy path)

- **Given** two active parts with the same base unit and a user with inventory.edit
- **When** they add part B as a one-way alternate of part A and then approve the pair
- **Then** the pair shows on the detail of A as "Approved" with approver and time, and `inventory.alternate.added` and `inventory.alternate.approved` are audited with the part ids and direction (no quantities or costs in the payload)

### INV-02-AC2: Direction is honoured

- **Given** an approved one-way alternate B for A and an approved two-way alternate D for A
- **When** the substitute picker is opened for a line planned with B, and again for a line planned with A, and for a line planned with D
- **Then** the picker for A offers B and D, the picker for B does not offer A, and the picker for D offers A

### INV-02-AC3: Unapproved alternate is never offered (negative)

- **Given** a pair that is added but not approved
- **When** a technician opens the substitute picker on a line for A
- **Then** B is not listed, and the part detail of A shows the pair as "Not approved"

### INV-02-AC4: Unapproved substitute refused without override (negative)

- **Given** a line planned for A with stock of A at zero and a technician without inventory.override who scans or types B (an unapproved alternate or an unrelated part)
- **When** they try to issue B to that line
- **Then** the issue is refused (403, reason `override_required`), no ledger row is written, the line is unchanged, and the message tells them to ask a user who holds the override

### INV-02-AC5: Unapproved substitute with override and reason

- **Given** the same line and a Supervisor who holds inventory.override
- **When** they issue B with a reason
- **Then** the issue succeeds, the line records A as `substituted_for_part_id`, the reservation held for A on that line is released in the same transaction, and `workorders.partline.substituted`, `inventory.reservation.released` and `inventory.stock.override` (reason, kind unapproved_substitute) are audited; a missing reason is refused with a field error

### INV-02-AC6: Approved substitute issued without override

- **Given** an approved pair and a technician with work_orders.execute
- **When** they issue B against a line planned for A
- **Then** no override is needed, the substitution is recorded, the reservation on A moves to fulfilled-by-substitute (released for A, issue posted for B), and the line shows "Substituted for A"

### INV-02-AC7: Integrity rules at add (negative)

- **Given** a user adding alternates
- **When** they add a part as its own alternate, add the same pair twice, add a pair whose base units differ, add a retired part, or add the pair B-for-A when a two-way A-B row exists
- **Then** each is refused with a field error and nothing is stored; the two one-way rows A-for-B and B-for-A are allowed as separate pairs and do not loop (no transitive search)

### INV-02-AC8: Suitability wins over approval

- **Given** an approved alternate B that is marked not suitable for the asset class of the line's asset (INV-03)
- **When** an issue of B to that line is attempted, with or without override
- **Then** it is refused with the suitability reason; an approved alternate does not bypass INV-03

### INV-02-AC9: Remove an alternate keeps history

- **Given** an approved pair already used in an issue
- **When** a user with inventory.edit removes the pair
- **Then** the pair no longer appears in pickers, `inventory.alternate.removed` is audited, and the earlier substitution on the work order line still shows A and B

### INV-02-AC10: Permission, scope and isolation (negative)

- **Given** a read-only auditor, a user of organization B, and a user holding inventory.edit only at one site
- **When** the auditor tries to add or approve, B asks for an A part or pair id, and the site-limited user edits an alternate of the org-wide part master
- **Then** the auditor gets 403, B gets 404 with the same body as a missing record, and the site-limited user is refused because part master data is held once per tenant and needs the all-sites grant [INF from lesson S1]

## Out of scope here

Quantity ratio between a part and its substitute; automatic substitution when stock is zero; kit substitutions (INV-19); the AI suggestion of alternates (no AI in this build); supersession with a successor part and end date (a later release).

## Open questions

- Second-person approval of an alternate: lean none; list for a storeroom practitioner.
- Whether a pair across different base units can ever be allowed with a ratio: lean no.

## Test notes

unit: direction resolution, no transitive search, duplicate and self-pair refusal. structural: audit names three segments and in the registry; the migration has FORCE RLS and no DELETE grant. integration: issue with approved pair, without override, with override and reason, reservation released, tenant isolation class named with "Isolation" and an owner-context negative control (NC1/NC2). E2E: add and approve pair on scr-prt-form; picker on scr-wo-parts-panel.

## Closure

Resolved in Run 5 R2: alternates (one live row per unordered pair, direction one_way|both, approval by a person other than the adder under rule inventory.stock alternate_two_person), offered on the work order Substitute dialog with "Needs approval" for an unapproved pair; substituting an unapproved alternate needs inventory.override at the site and a reason and writes inventory.stock.substituted (A1). Evidence: R2CatalogueTests, R2PartLineTests, run5-r2 E2E. Disposition: resolved, live-verified on the Developer stack.
