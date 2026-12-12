---
id: HCF-10
title: "Waiver and State-code record"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-10 (AST-19, PMS-22; REG [V] 482.41(b)(2), (b)(3), (c)(2); SME:WF); grounding G1 (HCF-10); scope default includes this Pack-2 row"
tag: PARTIAL
decisions: ["HR1", "HR26", "S4", "HD2"]
owner-overlap: "HCF-09 (same shape), HCF-40 (packet lists waivers, R4), HCF-51 (a regulated clock would block switch-off, so none is used here, R3)"
screens: ["Waivers and State-code findings list and form (healthcare/waivers)"]
components: ["record type hcf_waiver and layout (content)", "non-regulated review clock template (content) or report column", "report source pack_waivers"]
---

# HCF-10 - Waiver and State-code record

## Requirement

The licensee files, per site, a waiver or a CMS finding that a State code applies instead, with provision affected, who granted it, date, period, scope (building or portion), document and a review date. A template or checklist can link to it so the surveyor packet lists it. The product does not decide whether a waiver covers a provision.

Priority (F6): Should (Pack-2); included in this run by scope default.

## Grounding

Tag: PARTIAL, same shape as HCF-09 (record type plus layout, content only).
- Field kinds and document references as HCF-09 (`PackManifestValidation.cs:21`; `PackRecordService.cs:986`); links `pack_record_link` (M113).
- Review-date reminder: there is no generic reminder on a pack-record date field (not found by Reminder over Retention layouts, G1). Built route: a day clock template hosted by a pack review-task template, with overdue notices (`Work/ClockEventStarter.cs:36`, `Work/OverdueClockNotifier.cs`).
- A REGULATED clock would block pack switch-off (HCF-51), so the review clock must not be regulated.

## Design

- Record type `hcf_waiver` (regulated person-only, retention keep, addenda only): `kind` choice `cms_waiver|state_code_finding`, `provision_affected` text, `granted_by` text, `granted_on` date, `period_start` date, `period_end` date (optional), `scope_kind` choice `building|portion` and `scope_text`, `document` document_ref (required to close), `review_date` date, `site`.
- Review reminder: a NON-regulated day clock template `hcf.waiver_review` started from `review_date` on a pack review task (no breach blocks anything); overdue reaches the roles named in the pack setting. Fallback if the clock path proves heavy at build: report column "review date passed" on `pack_waivers`; this is flagged for reconciliation.
- Report source `pack_waivers`: per site, in force on a date, review passed. No coverage computation anywhere (notice statement says so).
- A checklist or test template can link to a waiver through `pack_record_link` of kind `document`/`pack_record`; the packet (R4) lists linked waivers.
- Audit and permissions as HCF-09; unknown or foreign ids 404.
- No migration.

## Acceptance

### HCF-10-AC1: file a CMS waiver with a review date
- **Given** Alpha, pack on, Ines at Plant 1 and a document "CMS waiver letter"
- **When** she creates `hcf_waiver` `{site: Plant1, kind: cms_waiver, provision_affected: "Corridor door hardware, east wing", granted_by: "CMS regional office", granted_on: 2026-03-01, period_start: 2026-03-01, period_end: 2027-03-01, scope_kind: portion, scope_text: "East wing level 2", document, review_date: 2026-12-01}`
- **Then** 201; `pack_record.created` audited; the list shows it with review date 2026-12-01

### HCF-10-AC2: review passes, no block
- **Given** the AC1 record and today 2026-12-02
- **When** the review reminder runs and the owner opens the list
- **Then** the record shows "review date passed" and a notice reaches the named role once; no work, switch or save is blocked

### HCF-10-AC3: no coverage decision (negative)
- **Given** the waiver and a door record
- **When** a user asks the product whether the door is "covered" (report, API, UI)
- **Then** no such field or verdict exists; the list only shows the facts filed; the strings scan finds none of "compliant", "covered by waiver verdict" wording

### HCF-10-AC4: closed waiver takes addenda only
- **Given** a closed waiver
- **When** a user changes period_end directly, then adds an addendum "Extended to 2028-03-01 per letter of 2026-11-01"
- **Then** the direct change is refused; the addendum is stored dated, with the author; the original stays visible

### HCF-10-AC5: cross-organization control
- **Given** an Alpha waiver and a Bravo administrator
- **When** Bravo calls `GET /pack-records/{Alpha waiver id}`
- **Then** 404 with the same body as an unknown id; control: Bravo reads a Bravo waiver, 200

### HCF-10-AC6: replay
- **Given** a create with operation key `waiver-0001`
- **When** sent 3 times
- **Then** one record, one audit row, one review clock

## Deferred

Who at the customer records waivers and where they live today (F6 open question). The clock-versus-report-column choice is confirmed at build.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. Waiver fields are immutable with addenda while open (corrections by addendum, the original stays visible).
