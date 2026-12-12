---
id: FDA-13
title: "Clean-and-inspect checklist attached by the food-contact flag"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-13 (F2.3); grounding G4 (FDA-13); Addendum PD22, PD25"
tag: PARTIAL
decisions: ["PD22", "PD25", "D4", "Run 9 PEN-43", "FD2"]
owner-overlap: "FDA-05 (R5 flags), FDA-07 and FDA-11 (R5 templates and the shared attach_flags key), FDA-14 (skip semantics), FDA-15 (verification), FDA-31 (R7 ReleasePending on the scan)"
screens: ["food/settings (help text: attach at creation only)", "work-orders/:id (checklist tab)", "checklists/templates/:id"]
components: ["food.pack.json checklist template food.clean_release (release_gate true)", "R5 attach_flags provisioner (reused)", "WorkOrderChecklists.FlagAttachmentsAsync (existing)", "IReleasePendingReader (Work.Contracts)"]
---

# FDA-13 - Clean-and-inspect checklist attached by the food-contact flag

## Requirement

For a work order on an asset flagged food-contact surface (FDA-05), the system attaches the customer's post-maintenance checklist automatically from pack data; the customer writes the steps (for example residue removed, lubricant wiped, guards back, cleaned and sanitized, ready for inspection). Step types are those of WOM-13, including actual values and a signature. Acceptance (F2): creating a corrective or PM work order on a flagged asset shows the checklist without the planner adding it; removing it needs a reason. Priority: Must (Pack-1). Source: 21 CFR 117.40(a)(1), 117.35(a), (d), 117.80(c)(1) as cited in F2; WOM-13. Core gap CG2 is refuted (built, PEN-43).

## Grounding

Tag: PARTIAL. Source: G4 FDA-13, re-verified on main 6bc2978c.

- Attach by flag is built: rule kind `pack_flag` (`Work.Contracts/ChecklistContracts.cs:102`); `WorkOrderChecklists.FlagAttachmentsAsync` attaches each live template with a pack-flag auto-attach rule once, when the flag is set (not cleared) on an asset of the order and the flag's pack is on at the order's site (`Work/WorkOrderChecklists.cs:75-120`); audit `workorders.checklist.attached_by_flag` (`WorkR6Contracts.cs:8`).
- A pack template attached only by `asset_class` (`Work/PackChecklistTemplates.cs:126-131`); R5 adds the `attach_flags` content key (R5 spec 3.3). R6 reuses it.
- Attachment is at creation only; no route removes a copied checklist (not found in `ChecklistEndpoints.cs` or `WorkOrderChecklists.cs`): "removing it needs a reason" is met vacuously and recorded.

## Design

- Content: template `food.clean_release` (`kind checklist`, `empty_allowed`, `starter true`, `release_gate true`, `attach_flags ["food.food_contact_surface"]`), four prompt steps all labelled starter, each `required`, `skippable`, `notify_on_skip`, `notify_roles ["food_safety"]` (R5 keys). No signature step, no number, no unit, no frequency. The `release_gate` boolean is R6's: it marks the template so `IReleasePendingReader` can tell a clean-and-release checklist from any other.
- A licensee that wants the checklist on `food.food_area_no_contact` assets adds its own attach rule on the existing screen; the shipped shell does not.
- Settings help text states: attached at creation only; a flag set after an order exists attaches to the next order; there is no removal, use skip with a reason (FDA-14).
- `IReleasePendingReader.ForAssetsAsync` (read only) answers true for an asset with a work order that is not closed, cancelled or declined, with a `release_gate` checklist copy that has a pending required step or that is Completed and awaiting verification.
- The licensee's own edits of its copy are never overwritten by a content adopt (R5 additions-only).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Floor lens (Rosalie Thibodeaux persona): eight steps on every pump change get tapped through without reading; keep the shipped list to four and let the customer cut it [SME]. Safety and records lens (Walter Fontaine persona): the checklist is the customer's own wording; the product must not appear to write a sanitation procedure, so every step is marked as a prompt to review [SME]. Planner lens (Marcus Delacroix persona): attach-at-creation only will surprise a planner who flags an asset mid-job; say it on the screen [SME].

## Acceptance

### FDA-13-AC1: a corrective and a PM order on a flagged asset carry the checklist
- **Given** Bayou Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago) with the Food pack on, filler pump FILL-04 carrying `food.food_contact_surface`, template `food.clean_release` provisioned, and Dana Ortiz (technician) and Priya Nair (planner)
- **When** Priya creates a corrective work order on FILL-04 and the PM engine generates a PM work order on FILL-04
- **Then** each order carries exactly one copy of "Post-maintenance clean and release (starter)" with its four steps pending, nobody added it, and one `workorders.checklist.attached_by_flag` row exists per order

### FDA-13-AC2: no checklist where the rule does not apply (negative)
- **Given** mixer MIX-02 with no food flag, FILL-04 whose flag Priya cleared before the next order, and a work order created on FILL-04 before its flag was set
- **When** Priya creates a corrective order on MIX-02, then on FILL-04, and then re-reads the earlier order; later the pack is switched off at Plant 1 and an existing order is read
- **Then** MIX-02 gets no copy, the FILL-04 order made after the clear gets none, the earlier order is unchanged (still no copy), a new order after the flag is set again gets one, and the order read after switch-off keeps its copy and stays readable

### FDA-13-AC3: replay and concurrency give one copy
- **Given** a create call for a corrective order on FILL-04 with client operation id OP-31
- **When** the same call is sent five times, two of them at the same instant from two devices
- **Then** exactly one work order, one checklist copy per template and one `attached_by_flag` row exist, and the other calls answer the same order

### FDA-13-AC4: tenant isolation with a control
- **Given** Alpha's FILL-04, Nadia Cole (administrator of organization Bravo, Food pack off) and Ravi Menon (Alpha, scoped to Plant 2 only)
- **When** Nadia reads the Alpha order and its checklist, Ravi reads it, and a content file whose template names an `attach_flags` code of another pack is loaded
- **Then** Nadia and Ravi get 404 with the same body and nothing changes, a Bravo order never receives an Alpha template, the load of the foreign-flag file is refused with file and path; control: Dana at Plant 1 reads the order and sees the checklist (200)

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA13_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
