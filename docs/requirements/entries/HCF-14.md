---
id: HCF-14
title: "Licensee-defined test and inspection templates per life-safety class"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-14 (PMS-01, PMS-19, WOM-13, WOM-48; REG [V] 482.41(e)(1); SME:WF, MD); grounding G2 (HCF-14); Addendum HR2"
tag: PARTIAL
decisions: ["HR2", "HR1", "HR3", "D6", "PMS-10"]
owner-overlap: "HCF-15 (regulated gate on the same PM), HCF-16 (results), HCF-11 and HCF-13 (class targets), HCF-31 (door template, R3)"
screens: ["PM schedule form (as built)", "Checklist templates (as built)", "Healthcare help panel: how to add a life-safety test (content text)"]
components: ["empty regulated inspection checklist templates per class (content)", "qualification_requirements item (content)", "PM schedule service (as built; class and pack_flag targets)"]
---

# HCF-14 - Licensee-defined test and inspection templates per life-safety class

## Requirement

A template is a checklist with a frequency, a performer role and the licensee's own source text, all typed by the licensee. No template ships populated. A template generates PMs through the PM engine and results are inspection records (HCF-16).

Priority (F6): Must (Pack-1).

## Grounding

Tag: PARTIAL. Reuse: checklist templates (class and flag target rules, empty allowed), the PM schedule, `ProducesInspectionRecord`. Net-new: none required; there is no single "test template" object (it is a checklist template plus a PM schedule).
- Template: `Data/HandWritten/Checklists.cs:13-38` (`ProducesInspectionRecord`, `Regulated`, versions); class or pack-flag rules with `AutoAttach` (`Work/ChecklistTemplateService.cs:705-778`).
- PM: `PmScheduleInput` (`Scheduling.Contracts/PmContracts.cs:287-294`): checklist template, `LeadTimeDays` (PMS-10), `AssigneeTeamId`, regulated attributes, `SourceCitation` (max 500, `PmScheduleService.cs:37`), `IntervalEffectiveDate`, targets asset, asset_class, location, pack_flag (`PmContracts.cs:34-40`), calendar trigger; one instance per target asset.
- Performer role: no "performer role" field; the performer is the assignee team plus `app.qualification_requirement` on `checklist_template` or `asset_class` (M097:36-70; missing qualification warns, D6).
- `Scheduling/PackPmDefinitions.cs:42-43` refuses regulated definitions without hard maximum and citation and `:113` skips one with no trigger, so `pm_definitions` cannot be used for an empty template (HR2).

## Design

- Pack data: per life-safety class one empty regulated `inspection` checklist template (no steps beyond the licensee's), starter label, `empty_allowed`; a `qualification_requirements` item naming a licensee-typed performer type (warn only); help text in content.
- NO `pm_definitions`, no interval, no source text shipped. The licensee creates the PM on the normal form: target class (or flag `healthcare.life_safety`), interval, `lead_time_days`, typed citation text and effective date. "Attached to the class, each asset gets a PM" is the class target resolving at generation (one instance per asset, generated on the PMS-10 lead time).
- Door round combining (Marcus): licensee-built routes (PMS-24) so one work order per round; discussed in R3.
- Tests (red-first): shipped content has no interval, no hard maximum, no pm_definitions (HCF-08 scan); a licensee PM targeting the class generates one instance per asset in the class and respects `lead_time_days`; a template with no steps cannot be completed as "all passed" (closeout needs an explicit finding, `Work/CloseoutService.cs:243`).
- No migration, no new route; audit events as built (`checklist template created`, PM schedule events).
- Permissions: PM create needs `pm.manage`; foreign class or template ids answer 404.

## Acceptance

### HCF-14-AC1: attached to a class, each asset gets a PM (source acceptance)
- **Given** Alpha with class "Emergency lighting" holding assets EL-001 and EL-002, an empty regulated template, and Marcus (planner) typing interval 1 month, citation text "Customer program section 4", effective date 2026-01-01, lead time 7 days
- **When** he saves the PM with target class "Emergency lighting"
- **Then** one PM instance per asset exists (EL-001, EL-002), each generates its work order 7 days before due; the product supplied no interval or text

### HCF-14-AC2: shipped content carries no frequency
- **Given** `healthcare.pack.json`
- **When** the structure test runs
- **Then** no `pm_definitions`, interval, `hard_max_value` or standards text is present

### HCF-14-AC3: qualification missing warns, never blocks (D6)
- **Given** a qualification requirement on the template and technician Tomas without it
- **When** he is assigned the generated work order
- **Then** a warning shows and the assignment proceeds with a recorded reason; nothing is blocked

### HCF-14-AC4: foreign target refused (cross-org negative)
- **Given** Marcus (Alpha) and a Bravo asset class id
- **When** he posts a PM whose target is the Bravo class id
- **Then** 404 same body as an unknown id; control: the Alpha class id is accepted

### HCF-14-AC5: replay and concurrency
- **Given** a PM create with operation key `pm-el-0001`
- **When** sent 3 times, and generation runs twice at the same moment
- **Then** one schedule and one instance per asset; no duplicate work orders (generator idempotency as built)

## Deferred

A wizard composing template and PM in one step is UI only and not built here. A "performer role" field beyond team and qualification is not built (disclosed variance from F6).

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. AC4: a foreign class target answers the built 422, identical to an unknown id (F1533), not 404.
