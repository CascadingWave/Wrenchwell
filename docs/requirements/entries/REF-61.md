---
id: REF-61
title: "Warning, not a block, when leak work is assigned without a certification"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R6"
status: Resolved
source: "F5 file row REF-61 (D6; S84 84.106(c)(1); S82 82.161(a)(1)); grounding G5 (REF-61); Run 14 Addendum RR23"
tag: PARTIAL
decisions: ["RR23", "D6", "RF9", "RR25"]
owner-overlap: "REF-41 and REF-43/44 (leak work order templates, R4), REF-59 (status), REF-62 (type group), REF-67 (reports, R7), REF-68 (stamp flags, R7), K12 (requirement edit, R7), Fleet qualification gate"
screens: ["Assign dialog (existing, extended)", "Compliance dashboard tile ref_cert_warnings", "Report: assignments with a certification warning"]
components: ["QualificationGate.MergeAsync (any_of_group)", "QualificationService.CheckAssignmentAsync", "manifest qualification_requirements any_of_group", "pack_assignment_warnings report source", "dashboard tile ref_cert_warnings"]
---

# REF-61 - Warning, not a block, when leak work is assigned without a certification

## Requirement

**Warning, not a block (D6).** Assigning leak work to a person with no active certification of any type shows a warning at assignment. A work order may still be assigned and its records saved: a blocked entry becomes an unrecorded addition. The warning and the performer's status are listed on the compliance dashboard.

Priority (F5 file): Must (Pack-1)

Source (F5 file): D6; S84 84.106(c)(1) ("repairs must be conducted by a certified technician"); S82 82.161(a)(1); SME:CL, WF

Open question (F5 file): Walter wants a hard block on closing; Colette does not (see log)

## Grounding

Tag: PARTIAL. The warn path and the requirement mapping exist; "no active certification of ANY type" and the dashboard list are the gaps.

- CG16 is built (Run 9 PEN-30, Run 12 S9, Run 13): requirement subjects `asset_class`, `asset_flag`, `checklist_template`, `work_order_template`, `permit_template`, `record_type` (`QualificationRequirements.cs:259-300`); pack provisioner `PackQualificationRequirements.cs:46-72`.
- Warn at assignment: `WorkOrderAssignments.cs:308-322`, `:375-420`; override reason required and audited (`RecordOverrideAsync`); warning codes persisted on the assignment (`WorkOrderAssignment.WarningCodes`, `WarningOverrideReason`, `AssignmentApproval.cs:42,45`). D6 is enforced in code: assignment is never blocked for a pack requirement (`QualificationRequirements.cs:87-93`); a requirement may block only at `check_at: signing` (`PackManifestValidation.cs:626-628`).
- F5-REF-61-2: requirement semantics are per type (`MergeAsync` :321-332). Four per-type rows would warn a Type I holder for missing Types II and III, and a Universal holder for everything. An additive `any_of_group` key and a group-aware merge are required.
- F5-REF-61-3: "listed on the compliance dashboard" has no source; the persisted warning codes make it a read (no new write).

Design:
- Manifest requirement rows with the same subject and `any_of_group` form one OR. The pack ships four rows (Types I, II, III, Universal) for each leak work-order template `ref_leak_inspection`, `ref_initial_test`, `ref_followup_test`, `ref_leak_repair` (R4 owns the templates), `check_at: assignment`, warn.
- Group warning codes by precedence: `qualification_group_suspended`, `qualification_group_expired`, `qualification_group_revoked`, `qualification_group_missing`; message "No certification of any of: Type I, Type II, Type III, Universal on record". `suspended` is added to the per-type reasons.
- Walter's block-on-closing wish is a customer data setting available only as `check_at: signing` on a record that has a signing slot; the pack default is warn; assignment is never blocked.
- Report source `pack_assignment_warnings` (open assignments with warning codes, appliance, person, override reason, age, the person's current state labelled "now") and tile `ref_cert_warnings`. The stamp-flag half of "the performer's status listed" is REF-68 (R7).

## Design

- No new table. Content: `qualification_requirements` rows with `any_of_group`; `report_definitions` and `dashboard_tiles` items.
- Permissions: assignment as built (`work_orders.assign`); report `reports.view` at the site; no new verb.
- Audit: `qualification.warning_overridden` as built (payload gains `warning_codes`); no new event.
- Loader: a requirement row naming a work-order template that the same file does not create and no existing one has is refused with the template code named (handler order: templates before requirements).
- RS isolation: assignment-check resolves ids under RLS; the report source is limited to the caller's sites and visible record types.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (compliance manager lens): recording must never be blocked, because the work was done and the record is the evidence; flag it and list it [INF].
- Walter (plant engineer lens): wants a hard block on closing; the signing-time setting is the honest middle: the record is saved, the sign-off waits [INF, U].

## Acceptance

### REF-61-AC1: no record, warning shown, assignment allowed, dashboard item (source acceptance)
- **Given** organization Alpha, pack on at Plant 2, work order WO-3301 from template `ref_leak_inspection` for appliance RA-114, and Marcus Oyelaran with no certification record
- **When** a planner checks and then assigns WO-3301 to Marcus with the override reason "No other technician on shift"
- **Then** the check returns warning `qualification_group_missing` naming the four types, the assignment is saved with `warning_codes` set and the reason, `qualification.warning_overridden` is written, and the report `pack_assignment_warnings` and the tile `ref_cert_warnings` list WO-3301 with Marcus

### REF-61-AC2: a Universal holder or any single type satisfies the group
- **Given** Priya Raman (Universal, active), Lena Brandt (Type I, active) and Dana Whitfield (Type II, active)
- **When** WO-3301 is checked for each of them
- **Then** no warning is returned for any of the three, and no dashboard row is created

### REF-61-AC3: suspended, expired and revoked are named, not hidden
- **Given** Tom Keane with only a Type I suspended on 2027-05-10, Ines Ward with only a Type II whose expiry 2027-04-30 has passed, and Marcus with only a revoked Type I
- **When** WO-3301 is checked for each on 2027-06-02
- **Then** the codes are `qualification_group_suspended`, `qualification_group_expired` and `qualification_group_revoked` (the precedence applies when a person holds several), each message names the person's state, and each assignment is still allowed with a reason

### REF-61-AC4: never a block; a block at signing only by customer setting
- **Given** the shipped content (`check_at: assignment`) and a second organization Bravo whose administrator set the requirement on record type `leak_inspection` to `check_at: signing`
- **When** Alpha assigns, saves a leak record and closes it for Marcus, and Bravo's Marcus-equivalent tries to sign
- **Then** Alpha's assignment, record save and close all succeed with the warning and flags listed; Bravo's assignment and save succeed, and only the signature is refused with the existing signing-gate message; no scenario blocks an assignment

### REF-61-AC5: other organization, other site, and negative control (cross-org)
- **Given** Alpha WO-3301 at Plant 2, a Bravo planner, and an Alpha user with `reports.view` only at Plant 7
- **When** the Bravo planner calls the assignment check for WO-3301, and the Plant 7 user opens the report
- **Then** the check is 404 with the same body as an unknown id, the report returns no Plant 2 rows; negative control NC1 (the Plant 2 planner reads the report, sees WO-3301) and NC2 (the Bravo planner checks a Bravo work order, 200)

### REF-61-AC6: replay, concurrency and audit
- **Given** WO-3301 and operation id OP-4
- **When** the assignment is posted five times with OP-4, two planners assign two different people to the same work order at the same moment, and once with a failing audit writer
- **Then** one assignment row and one override audit row exist for OP-4; the concurrent pair follows the existing assignment concurrency rule (one wins, the other gets the existing 409) with a warning row only for the saved assignment; the failing writer rolls back the assignment

## Deferred

The stamp-flag list on the dashboard and the "certification missing on a record" data-quality item (REF-68, R7); report formula text (REF-67, R7); the type group by pressure class (REF-62).
