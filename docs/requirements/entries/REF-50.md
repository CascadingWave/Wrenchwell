---
id: REF-50
title: "ALD register with annual audit and calibration, and an advisory flag"
module: "Pack C Refrigerant (REF)"
priority: Should
phase: run14
slice: "F5"
round: "R5"
status: Resolved
source: "F5 file row REF-50 (S84 84.106(g)(4), (l)(6); S84 84.108(a) to (i); S82 82.157(g)(4), (l)(4); DB5; SME:CL); grounding G4 (REF-50)"
tag: PARTIAL
decisions: ["RR19", "RR1", "RR13", "RR4", "RR22", "Run 9 PEN-41"]
owner-overlap: "REF-04 appliance asset (R1), REF-51 relief (same round), REF-52 alert (same round), REF-58 retire (ALD retire guards), REF-67 reports (R7), REF-02 content gates (R1)"
screens: ["ALD list and detail (refrigerant/ald)", "Coupling panel on appliance detail (existing)", "Report ref_ald_advisory"]
components: ["asset class refrigerant_ald", "pm_definitions ref_ald_audit and ref_ald_calibration", "ald_audit_record and ald_calibration_record types", "asset_coupling kinds ref_ald_coupling_kinds", "served source pack_ald_advisory", "activation_date_source on pm_definitions"]
---

# REF-50 - ALD register with annual audit and calibration, and an advisory flag

## Requirement

**ALD register and annual audit and calibration.** An automatic leak detection system record: the appliance or portion of the appliance covered; type (detects refrigerant in air; monitors surroundings in another way; monitors appliance conditions); installation date and installer; manufacturer instructions reference; last audit date; last calibration date. Audit and calibration are regulated PMs with a yearly hard maximum from content. An advisory flag shows when the appliance is commercial refrigeration or industrial process refrigeration with a full charge at or above the content threshold (1,500 lb in the source) and no ALD is recorded, with the install dates from the source. The sensor figures of the source (10 ppm detect, 100 ppm alert, 50 lb or 10 percent of full charge, whichever is less) are stored as content for the customer's checklist, not tested by the product.

Priority (F5 file): Should (Pack-1)

Source (F5 file): S84 84.106(g)(4), (l)(6); S84 84.108(a) to (i) [V]; S82 82.157(g)(4), (l)(4); DB5; SME:CL

Open question (F5 file): none

## Grounding

Tag: PARTIAL. The F5 "ALD register" needs no table: an asset, two PMs and two pack record types cover it (G4 F5-REF-50-1; a table would fork Module A). RR19 makes ALD an asset class.

- ALD as a child asset with required, effective-dated attributes: class `pack_config.required_fields` (`ClassPackConfigContracts.cs:12-60`), `attribute_definitions` (Run 9 PEN-17); components with an own identifier were built for cranes (S19, `EquipmentR12.cs:23`).
- Audit and calibration as regulated PMs on a class target: `PackPmDefinitions.cs:75-140`; completion by signed records through `completion_sources`; overdue is `HardMaxDueLocalDate` and `IOverdueRegulatedReader` (`FleetR3SchedulingContracts.cs:44-58`). "Last audit" and "last calibration" are the PM instances' `LastCompletionLocalDate` (`PmProgress.cs:40`), not stored attributes.
- Report sources are a code registry (`PackReportingHandlers.cs:123` `Served`); definitions are data over registered sources.
- Coupling with dated periods and a kind list exists (Run 9 PEN-41, Run 13 as-of read `UnitsOnAsync`).

F5- findings (G4):
- F5-REF-50-1: no new table.
- F5-REF-50-2: the covered portion has no home on an asset link; this spec uses an `asset_coupling` (kind from `ref_ald_coupling_kinds`, `note` = the covered portion), which is dated and audited, instead of the pack link or attribute G4 offered.
- F5-REF-50-3: the advisory is NOT pure data: a served read-only source reads appliance category, effective full charge and the presence of a coupling; threshold and install dates are content. It never blocks and never says non-compliant.
- F5-REF-50-4: sensor figures are content on a checklist template, not tested.
- Added by this spec: a class-target PM instance activates on `today` at switch-on, which would start a 2025 ALD's yearly audit late; a pm_definitions key `activation_date_source {attribute ald_install_date}` makes the first audit and calibration due one year after the install date.

## Design

- Content: asset class `refrigerant_ald` (pack_config: required fields `ald_type` and `ald_install_date`, protected fields, `action_verbs`, `retire_guards`), attributes `ald_type` (list `ref_ald_types`), `ald_install_date`, `ald_installer`, `ald_instructions_ref`; PM definitions `ref_ald_audit` and `ref_ald_calibration` (regulated, 12 months hard max and interval, citation, `activation_date_source`, `completion_sources` `ald_audit_record` or `ald_calibration_record`, `regulatory true`); record types `ald_audit_record` and `ald_calibration_record` (one technician slot, lock on signing, `performed_on` performed field); checklist template `ref_ald_sensor_checklist` (starter, figures as text items with citation); coupling kinds list; ruleSet `refrigerant.rule.84_106.ald` (`advisory_min_full_charge_lb`, `install_by` dates, `relief_requires`).
- Register: an ALD is created under the equipment asset with a class `refrigerant_ald` form (type and install date required); the appliance it covers is a coupling started by a person with `assets.edit` at both sites (existing route, existing audit `assets.coupling.started`), the covered portion in the note.
- Status: the ALD panel shows audit and calibration last dates, due dates and overdue from the PM instances; a lapse shows "audit overdue since 2027-11-10" and feeds REF-51.
- Advisory: served source `pack_ald_advisory`: appliances of category commercial refrigeration or industrial process refrigeration with effective full charge at or above the content threshold and no coupling to an ALD on today's site-local date; an unknown full charge is listed in a separate group "full charge unknown, advisory not evaluated" (never evaluated as zero); install-by dates shown as information. Report definition `ref_ald_advisory` and a tile. Never blocks work.
- Audit: existing PM, record, coupling and class events (`assets.assetclass.pack_provisioned`, `assets.coupling.*`, `scheduling.pmcycle.completed_by_record`). No new event.
- Permissions: ALD and coupling edits by `assets.edit` (class verbs via R1 `action_verbs`); records by `refrigerant.create`; the advisory by `reports.view` and `refrigerant.view`.
- Retention: R6 defaults; the ALD records follow the ALD asset and the three-year floor.
- Migrations: none.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette Landry [SME]: the 1,500 lb systems are the ones this matters for; an ALD that nobody calibrates is worse than none because the file says "protected" [INF].
- Walter Fontaine [SME]: say "no ALD recorded", never "required and missing"; whether the rule applies to this appliance is the customer's call [INF].
- Anil Raman [SME]: last audit and last calibration come from the maintenance history, not from a typed date, so they cannot drift from the evidence [INF].

## Acceptance

### REF-50-AC1: an ALD with calibration 13 months ago shows overdue (source acceptance)
- **Given** Alpha, ALD asset ALD-7 (class `refrigerant_ald`, type "detects refrigerant in air", installed 2025-11-01) with a signed audit 2027-11-02 and a signed calibration 2026-11-10, today 2027-12-10
- **When** a user opens the ALD panel and `GET /scheduling/inspections`
- **Then** the calibration shows overdue since 2027-11-10 (30 days), the audit shows current until 2028-11-02, and the regulatory tracker lists the calibration instance as overdue

### REF-50-AC2: advisory for a 1,600 lb commercial system with no ALD (source acceptance)
- **Given** appliance RC-501 (commercial refrigeration, full charge 1,600 lb effective 2026-01-01, no ALD coupling), appliance RC-502 (1,400 lb), appliance RC-503 (commercial, full charge blank)
- **When** a viewer runs report `ref_ald_advisory`
- **Then** RC-501 is listed with the wording "no ALD recorded" and the install-by information, RC-502 is not listed, RC-503 is in the group "full charge unknown, advisory not evaluated"; coupling an ALD to RC-501 removes it; no string says non-compliant or required

### REF-50-AC3: first audit due one year after install, not after registration
- **Given** ALD-7 registered on 2026-03-01 with `ald_install_date` 2025-11-01 and no prior audit
- **When** the PM instances are created
- **Then** the audit and calibration first due dates are 2026-11-01 (hard max from the activation date 2025-11-01), not 2027-03-01; an ALD with no install date falls back to the creation date and the form requires the date (422 `required_field`)

### REF-50-AC4: audit and calibration complete separate PMs
- **Given** ALD-7 with both instances due
- **When** Tanya signs an `ald_audit_record` with `performed_on` 2027-11-02
- **Then** only the audit instance completes (`scheduling.pmcycle.completed_by_record`), the calibration stays due, and a `performed_on` in the future is 422 `pm_performed_date_in_future`

### REF-50-AC5: coupling records the covered portion and its period
- **Given** ALD-7 and appliance RC-204
- **When** Hannah (`assets.edit` at both sites) starts a coupling of kind "ALD covers appliance" from 2026-05-01 with note "evaporator section only", then starts an overlapping second coupling for the same pair
- **Then** the first is saved and `assets.coupling.started` is written, the second is 409 by the overlap rule; a user with `assets.edit` at one site only is 403

### REF-50-AC6: isolation and permissions with negative controls
- **Given** Alpha's ALD-7, Bravo's administrator, an Alpha viewer at another site
- **When** each reads the ALD detail, the advisory report and tries to sign an audit record
- **Then** Bravo and the other-site viewer get 404 with the same body as a missing id and see no ALD tag in the advisory; NC1 (an Alpha user at Cold Store 2 reads, 200), NC2 (Tanya signs an audit, 200)

### REF-50-AC7: sensor figures are content, never evaluated
- **Given** the shipped checklist `ref_ald_sensor_checklist`
- **When** a structural test scans the Calculations, Retention and Scheduling code and the checklist run
- **Then** the figures exist only as text items with a `citation` property, nothing in code compares a reading with them, and the checklist is marked starter

## Deferred

A live sensor feed or trigger (DB5, Pack-1 has no live sensor trigger); the install-by date warning as a clock (information only here); fire suppression equipment (not covered by the pack).
