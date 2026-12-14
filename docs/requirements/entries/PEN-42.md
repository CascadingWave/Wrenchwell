---
id: PEN-42
title: "Derived valid-through date feeding the reminder service"
module: "Pack enablement (PEN, Module K)"
priority: Should
phase: run9
slice: "K"
round: "R6"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-K-pack-enablement.md K5 row PEN-42; CG-34; F4 FG7; FLT-39, 41; grounding K5.md section PEN-42"
tag: PARTIAL
decisions: ["PMS-22 pattern", "PK12", "Addendum D6", "Addendum D19", "Addendum D28", "Addendum D29", "Addendum D30"]
owner-overlap: "PEN-13 (pack record types, R2, the record that is derived from), PEN-34 and PEN-36 (same reminder claim pattern), INV-30 calibration next_due (unchanged), InspectionService seal, ReminderService, asset detail"
screens: ["Asset detail: Valid-through panel (existing detail pattern, no new screen)"]
components: ["ValidityDeriver (Scheduling module, new)", "app.derived_validity", "DerivedValidityJobs (Worker, new)", "rules set assets.validity (data)"]
---

# PEN-42 - Valid-through date

## Requirement

Full source text: "**Valid-through date.** A record can carry a **derived valid-through date** computed from pack rules over its content (all components passed; 12 months from the end of the month). It feeds the expiry service (PMS-22) and shows on the asset" Priority: Should (Later). Source: CG-34; F4 FG7; FLT-39, 41. Open question: none.

## Grounding

Tag: PARTIAL. REUSE: the inspection valid-through computation, the shared reminder claim table and the supervisor notice pattern, the rules lookup, the asset detail screen. NET-NEW: a generic derived-date store, a rule-driven derivation, the display on the asset, the reminder job for it.

- `app.inspection_instance.valid_through_local_date date` (M051_Inspections.sql:189), set in `InspectionService.SealAsync` (Scheduling/InspectionService.cs:383-390) as the earlier of the certificate expiry and the performed date plus the hard maximum; exported as `valid_through_derived` (InspectionService.cs:79) (K5.md PEN-42).
- `calibration_record.next_due` and the `calibration_record` reminder item type (InventoryR4Jobs.cs:278; M066:27) and `vendor_insurance_certificate.expires_on` (M062) show the claim pattern (K5.md).
- `app.reminder_log` claim: `INSERT ... ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING` before sending (InsuranceReminders.cs:87-89; InventoryR4Jobs.cs:310-312); item_type CHECK `reminder_log_item_type_check` widened per run (M066:26-29), C# list `ReminderItemTypes` (Run4PmGeneration.cs:126).
- `ValidThrough` appears only in Scheduling files; Assets detail shows none (K5.md grep of Assets found none).

SAF findings:
- SAF-42a: PMS-22 says it owns "the single expiry-and-reminder service". In code there is no single service; ReminderService (Scheduling/ReminderService.cs:27), InsuranceReminders.cs, InventoryR4Jobs.cs and Warranties.cs each have a job, and the common part is the `app.reminder_log` claim table. PEN-42 follows that pattern; it does not claim a single service.
- SAF-42b: warranty expiry (AST-21) does not use reminder_log (Warranties.cs:128-139, event `warranty.expiry_alerted`). PEN-42 does not change that and states the PMS-22 gap only; fixing AST-21 is out of scope.
- Dependency: the "record" that carries the date for pack content is a PEN-13 pack record (built in R2, `app.pack_record`). Until R2 is merged the build uses the inspection instance and the test fixture type from the same pack record registry.

## Design

Approach (D19, D1, D30): the derivation is core code selected by a code name; the pack data supplies parameters. No customer formula, no AI path.

Derivation codes (fixed set in `ValidityDeriver`, each pure and unit-tested): `inspection_hard_max` (the existing earlier-of rule, moved behind the interface and reused, not rewritten), `end_of_month_plus_months` (valid through the last day of the calendar month that is N months after the month of the performed date), `performed_plus_days`. Each derivation first checks the condition `requires_all_passed` (every required component or step of the source record has result pass or done within limits); a source that does not meet it produces no valid-through row.

Pack data: a rule set `assets.validity.<record_type_code>` read through the existing rules lookup (versioned, effective-dated, drafts need approval as any rule set): keys `derivation` (one of the codes), `months` or `days`, `requires_all_passed` (bool), `lead_days` (list, for example 30, 14, 7, 0). No new rule table.

New table `app.derived_validity` (new migration, number assigned at build; M080 recipe): columns `org_id, id, record_type text, record_id uuid, asset_id uuid, site_id uuid, derivation_code text, rule_set_version_id uuid, valid_through date NOT NULL, derived_from jsonb` (performed local date, components counted, run values as text; never edited), `state text CHECK IN ('current','superseded')`, `superseded_by_id uuid NULL`, `derived_at timestamptz`, audit columns. FKs carry org_id: `(org_id, asset_id)` to asset, `(org_id, site_id)` to site, self FK for superseded_by. Partial unique index `ux_derived_validity_current ON (org_id, record_type, record_id) WHERE state = 'current'`. A trigger `tg_derived_validity_frozen` (WW003 recipe) freezes every column except state and superseded_by_id, so a stored date is never edited; a correction is a new row that supersedes the old one. No DELETE grant.

Execution: when a source record reaches its closing or signed status (pack record via the PEN-13 closing status; inspection instance at seal) the owning service calls `ValidityDeriver.DeriveAsync` in the same transaction; an addendum correction of the source calls it again and the previous current row becomes superseded. A failed component produces no row; the previous current row stays until its own date.

Reminders: `app.reminder_log` item_type CHECK widened with `derived_validity` (drop and re-add the same-named constraint NOT VALID then VALIDATE, M066 pattern) and mirrored in `ReminderItemTypes`. Worker job `DerivedValidityJobs` (static class in Hosting, one line in `OrganizationJobs.cs`, idempotent every cycle) claims one row per (derived_validity id, threshold `d30`, `d14`, `d7`, `d0`, `expired`) and notifies the supervisors of the asset's site once per threshold through the existing notification template path (new template `derived_validity_due` in the seed). Dates compare in the asset site's time zone.

Endpoints: `GET /assets/{id}/validity` (`assets.view`) returns the current rows (record type, valid_through, days left, source record id) (no new report route is added). Rule data changes use the existing rule-set routes. Error codes reuse the existing 404 for a missing or out-of-scope asset.

Audit events: `assets.validity.derived` (row created; source record, derivation, result), `assets.validity.superseded` (old row replaced; reason: addendum), `assets.validity.reminded` (system actor, one per claimed threshold). Retention record type `derived_validity`, trigger event `created`, `purge: false`, follows the source record where the type is known (`follows` not used: the source is polymorphic), registered in `system-seed.json`; catalog row in `SchemaCatalogExtras`. Notification template and reminder claim need no new permission.

Asset detail: a Valid-through panel (existing detail pattern) lists type, date, days left and the source record link. Protected attributes: valid_through is derived and read-only; no screen or route sets it and AI has no write path (D30).

RS: tenant isolation (new table, FORCE RLS), audit (three new events, same transaction), retention and export (new record type, tenant export automatic). No role or signature change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Terrence Boudreaux [SME]: the annual vehicle inspection is valid through the end of the month a year later in many programs; the date must be derived from the record, not typed, or two shops will disagree [INF].
- Walter Fontaine [SME]: the reminder on the date matters more than the date; the claim table must stop a second send after a Worker restart [SME].

## Acceptance

### PEN-42-AC1: derivation from pack rules over record content

- **Given** the fixture pack rule set `assets.validity.annual_inspection` with derivation `end_of_month_plus_months`, months 12, requires_all_passed true, lead_days 30, 14, 7, 0; and a closed pack record "Annual inspection" on asset V-17 performed 2026-03-15 with all 12 components passed
- **When** the record reaches its closing status
- **Then** one current `app.derived_validity` row has valid_through 2027-03-31, the asset detail Valid-through panel shows "Annual inspection, valid through 2027-03-31", and the same rule on a record performed 2027-02-10 gives 2028-02-29 (leap year handled by calendar month end)

### PEN-42-AC2: a failed component produces no date; the earlier date stays

- **Given** V-17 holds a current valid-through of 2027-03-31 and a new annual inspection on 2027-03-01 has one component failed
- **When** the record is closed
- **Then** no new derived_validity row is written, the old row stays current, the panel still shows 2027-03-31, and no `assets.validity.derived` event is written for the failed record

### PEN-42-AC3: the date feeds the reminder service once per threshold

- **Given** V-17 valid through 2027-03-31 at site Baton Rouge (America/Chicago) with lead_days 30, 14, 7, 0
- **When** the Worker job runs on 2027-03-01, again 20 minutes later, and on 2027-03-17
- **Then** the first run claims one `reminder_log` row (item_type `derived_validity`, threshold `d30`, due_local_date 2027-03-31) and notifies the site supervisors; the second run sends nothing (dedupe); the third claims `d14`; and each claim wrote `assets.validity.reminded`

### PEN-42-AC4: correction by addendum supersedes, never edits

- **Given** the 2026-03-15 record with valid_through 2027-03-31
- **When** an addendum corrects the performed date to 2026-02-27 with reason "wrong date copied from the paper form"
- **Then** a new current row with valid_through 2027-02-28 exists, the old row is `superseded` with superseded_by_id set, an UPDATE of valid_through on either row fails with WW003, and `assets.validity.superseded` and `assets.validity.derived` are written in the same transaction

### PEN-42-AC5: tenant isolation with a negative control

- **Given** organization A with a current row for asset V-17 and organization B with its own assets
- **When** an administrator of B requests `GET /assets/{V-17 id}/validity` and a user of A without a role at the Shreveport site requests the validity of a Shreveport asset
- **Then** both get 404 with the same body as an unknown asset id and see no row; control (NC1_, NC2_): the owner context reads and writes A's own row and is not refused by the policy; the Worker job for organization B never claims A's rows

### PEN-42-AC6: the inspection path is unchanged and shows on the asset

- **Given** an inspection instance sealed 2026-03-15 with certificate expiry 2026-12-31 and a hard maximum of 365 days
- **When** it seals
- **Then** `inspection_instance.valid_through_local_date` is still 2026-12-31 (earlier of the two, unchanged), a derived_validity row with derivation `inspection_hard_max` shows the same date on the asset, and the existing inspection tests pass unchanged

## Deferred

The single expiry-and-reminder service claimed by PMS-22 and the warranty alert (AST-21) are not unified here (SAF-42a, SAF-42b); both keep their own jobs. The orchestrator may open a separate row for that.

## Resolution (Run 9 R6)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 7aa9047d (QA, before the code; WIP d89cf392); code 6200dda0 and e30c2845 (M100 and the R6 backend), 45c70b07 and dd07ffb1 (screens), dccd6bbe (QA fixes of its own red tests).
- Suites: unit 2211/2211; structural Run9RoundR6 64/76 red -> 76/76, regression slices 138/138, 19/19, 101/101; integration R6 120/120 red -> every R6 class green (Checklist 15, PartCheck 10, Coupling 7, Validity, Instrument, TimedEntry 10, Sweep 2, Isolation 61), regression Checklist|Step 213/214 (the then test-side PEN44_AC3, fixed), Timeline|Meter 65, Calibration|Instrument|Inspection 73, Part|Stock|Inventory|Purchas 268/270 (the two then test-side PEN46 tests, fixed), Reminder|Notification 51, Isolation 1527, Run9.R5|R5Fix|R5K684 82; frontend R6 specs 18 red -> 19/19, full 2021/2021; ng build initial 599.00 kB of 600 kB; E2E run9-r6 first pass 3/3, then 3/3 twice; route sweep 2/2 (staff 104/112, operator 10/11, 0 errors); run9-r1..r5 + assets-r4 + locations-r4 21/21 (covers the E2E owed since R5-FIX and K684); 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Couplings, derived validity, limit sets, instruments, part checks and timed entries are RS for Owner (Gate 5: K704-K716). Deferred UI recorded in finding R9-F21. The orchestrator closes after merge.
