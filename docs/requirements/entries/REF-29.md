---
id: REF-29
title: "Clock templates as pack content, with kinds, caps, successors, pause rules and variant length"
module: "Pack C Refrigerant (REF)"
priority: Must
phase: run14
slice: "F5"
round: "R3"
status: Resolved
source: "F5 file row REF-29 (PMS-21; PLT-37; S84 and S82 as cited); grounding G3 (REF-29); Addendum RR12"
tag: PARTIAL
decisions: ["RR12", "RR13", "RR4", "RR14"]
owner-overlap: "REF-02 (R1: content versions, adopt), REF-31 to REF-35 (this round), REF-37 (R4: warnings), REF-40 (R4: shutdown action), REF-46 (R4: cap computed on the extension record), REF-50 to REF-55 (R5: hook-started templates), REF-03 (R1: provisional flag uses the same provisioner)"
screens: ["Pack admin clock template list", "Appliance clocks panel"]
components: ["ClockTemplatesPackHandler", "PackClockReviewTemplateProvisioner", "ClockTemplateService (publish new version)", "app.clock_template_version (pause_event_filter, resume_event_filter, variant_length)", "ClockEventCodes allow-list"]
---

# REF-29 - Clock templates as content

## Requirement

Each clock is a content template: name; rule set; start event type; length and unit (days or months); variant length when an industrial process shutdown is required; cap rule; successor clocks; pause rule; citation; effective date. The templates the sources support: repair and initial verification 30 days (120 with a shutdown) from the exceedance; follow-up verification 10 days; extension request 30 days (120) and estimate-change notice 30 days; retrofit or retirement plan 30 days from a trigger; plan completion one year; relief request within 180 days of the plan date; schedule-extension request within seven months; second industrial extension request before the end of the ninth month; ALD leak-rate calculation 30 days (120) from an alert; chronic leaker report by March 1 of the following year; ALD installation within 30 days, or by Jan 1, 2027 for appliances installed on or after Jan 1, 2017 and before Jan 1, 2026. The 82.157 set carries its own templates.

Priority (F5 file): Must (Pack-1)

Source (F5 file): PMS-21; PLT-37; S84 and S82 as cited

Open question (F5 file): Months and fixed-date clocks need engine support (CG1)

## Grounding

Tag: PARTIAL. CG1 is stale: months, fixed date and the cap function exist in the engine. The gap is the pack manifest item.

- Engine: `ClockUnits` days, months, `ClockKinds.FixedDate`, `ClockRule` with `StartDayCounts`, `EndInclusive`, `Roll` (`Work.Contracts/ClockContracts.cs:17-27,55-58,79-150,158-199`); cap anchors `ClockCapAnchors.SecondInput` (`:41-45`).
- Manifest: `clock_templates` validates `{code, name, unit, value, regulated, hard_max_months, citation, effective_from, warn_lead_days, extension_max_count, start_day_counts, end_inclusive, roll}` and the provisioner writes ONE duration or working-days version per item (`Work/PackClockReviewTemplates.cs:60-105,195-231`, kind forced `:203`). It never updates an existing code (`:196-197`), so a content v2 length change silently does nothing (F5-REF-29-3 of G3, R-D).
- F5-REF-29-1: a shipped template never listens to an event today; start code, filter, policy, successor, pause fields, kind, cap, fixed fields and variant are not accepted.
- F5-REF-29-2: `clock_templates` is not in `CitedKeys`; a regulated item must carry citation and effective date (`:93-96`), enforced by content convention and a test.
- Spec section 2.2 lists the templates and their start modes.

## Design

- Manifest keys (spec 2.3): `kind`, `cap_days`, `cap_anchor`, `fixed_month`, `fixed_day`, `fixed_year_offset`, `start_event_code`, `start_event_filter`, `repeat_event_policy`, `next_template_code`, `pause_allowed`, `pause_event_code`, `pause_event_filter`, `resume_event_code`, `resume_event_filter`, `pause_extends_cap`, `variant_length`. Codes checked against `ClockEventCodes.AuditEventOf`; unknown keys refused with file and path.
- Provisioner: new version for a changed existing code (effective from the item date, never an update, running clocks untouched, audit `clocks.template.version_added`); idempotent by (code, content hash); successor resolved in a second pass.
- Migration M241 adds `pause_event_filter`, `resume_event_filter`, `variant_length` to `clock_template_version`.
- Content: the 84.106 templates of spec 2.2 with extension count 0, citation property, effective date, unverified. The 82.157 values are not shipped (OQ1); codes reserved.
- Permissions: loading is the pack switch and adopt (`configuration.edit`, R1); admin template edits stay `clocks.administer`; the pack screen is read with `clocks.view`.
- Audit: `clocks.template.created` (as built), `clocks.template.version_added`.
- RS: a template row belongs to an organization; an organization never sees another's templates (RLS).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Colette (counsel lens) [SME]: every length needs its paragraph and an effective date on screen, with an unverified chip until someone confirms it [INF].
- Priya (admin lens) [SME]: when the length changes I need a new version, not a silent edit, and running clocks must stay put [INF].

## Acceptance

### REF-29-AC1: each template shows citation and effective date (source acceptance)
- **Given** the pack switched on for Alpha at Depot North
- **When** Dana Whitfield opens the clock template list
- **Then** every `ref84.*` template shows its length and unit, rule set, start event, variant length where present, cap rule, pause rule, citation and effective date 2026-01-01 with an "unverified" chip, and a template without citation or effective date is refused at load with file and path

### REF-29-AC2: kinds and fields reach the engine
- **Given** items `ref84.chronic_report` (fixed_date, 1 Mar), `ref84.extension_cap_components` (capped, 30 days, cap 180 days, anchor start) and `ref84.repair` with variant length 120
- **When** the switch-on provisions them
- **Then** the version rows carry kind `fixed_date` with month 1 day 1, kind `capped` with cap 180 and anchor `start`, and `variant_length` 120 on the repair version; a `fixed_date` item that also sets `value` is refused

### REF-29-AC3: changing a length creates a new version and does not alter running clocks (source acceptance)
- **Given** a running `ref84.repair` clock started 15 Jun 2027 on version 1 (30 days) and content v2 setting 25 days effective 2027-07-01
- **When** Dana adopts v2 (R1 action)
- **Then** `clocks.template.version_added` is written once, version 2 exists effective 1 Jul 2027, the running clock keeps version 1 and its due date, and re-running the adopt adds no third version

### REF-29-AC4: unknown or unresolved fields are refused (negative)
- **Given** a manifest item with `next_template_code` that matches no template, another with `start_event_code` not in the allow-list, and one with an unknown key `lenght`
- **When** the pack loads
- **Then** each is refused with the file path and key; no template row is written for the refused items

### REF-29-AC5: cross-organization isolation
- **Given** Alpha has the pack on and Bravo does not
- **When** a Bravo administrator calls `GET /clocks/templates` and `GET /clocks/templates/ref84.repair/impact`
- **Then** Bravo sees no `ref84.*` template (404 on the code), Alpha's administrator sees them (NC1); switching the pack on for Bravo creates Bravo's own rows with Bravo's org id and none for Alpha (NC2)

### REF-29-AC6: replay and concurrency
- **Given** the switch-on invoked twice and two administrators adopting v2 at the same time
- **When** both complete
- **Then** each template code exists once, version 2 exists once, and the loser of the race gets the existing version back with no error and no duplicate audit row

## Deferred

The shutdown variant action and clock column are REF-40 (R4); the second input and recorded extension for the capped clock are REF-46 (R4); starting the hook-started templates is by their owning rows (R4, R5). The 82.157 template values are loaded when a practitioner supplies them.
