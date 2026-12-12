---
id: SAF-64
title: "Safety data sheet access behavior"
module: "Pack A Safety (SAF, Module F1)"
priority: "Should (Pack-1 online; offline with 1b)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-64 (SAF-08 merged); core INV-04; Run 8 offline documents; no core gap id"
tag: PARTIAL
decisions: ["Run 12 Addendum S20", "Run 12 Addendum S22", "Run 12 Addendum S28", "Run 12 Addendum S29", "Run 12 Addendum S30"]
owner-overlap: "INV-04 hazardous flag and SDS attachment, WOM-26 safety panel, SAF-69 packet, SAF-70 dashboard, SAF-33 report definitions, Run 8 offline document marks"
screens: ["Safety data sheets on the work order safety panel", "SDS list by area (print page)", "Part SDS details and use areas"]
components: []
---

# SAF-64 - Safety data sheet access behavior

## Requirement

Full source row text (verbatim):

| SAF-64 | **Safety data sheet access behavior.** For parts and chemicals flagged hazardous (INV-04), the work order safety panel shows the sheet with **no extra barrier**: no separate sign-in, no more than the tap count set with a practitioner, readable on a phone. The pack adds: the area or location where each chemical is used; the sheet revision and date received; an access report; and a printable list of sheets per area for the licensee's backup method if the system is unavailable. The pack records access; it does not decide whether the licensee's method meets the "no barrier" test. | Should (Pack-1 online; offline with 1b) | REG [V] 1910.1200(g)(8) (electronic access allowed if no barriers to immediate access in each workplace), (g)(10); CORE INV-04; SAF-08 merged | Hazard communication training, labels and written program ((h) and others) were not read |

## Grounding

Tag: PARTIAL (G4). REUSE: the hazardous flag on `app.part`, one current SDS with history on `app.part_attachment`, the content route, the parts panel on a work order, the generic report runner and export. NET-NEW: sheet revision label and date received, use area, an access audit event, the sheet on the safety panel, the access report, the printable per-area list.

Evidence (G4; paths relative to C:\REPOS\Wrenchwell_run12):
- `app.part.hazardous` and `app.part_attachment(kind IN ('photo','sds','other'), superseded_at, superseded_by, removed_at)` (`backend/src/Wrenchwell.Data/Migrations/Sql/M061_InventoryContext.sql:172-190`): no revision label, no received date beyond `created_at`, no area.
- Work order parts panel carries `Hazardous` and `SdsId` (`backend/src/Wrenchwell.Modules.Work/WorkOrderPartLines.cs:207`, `WorkOrderPartLinesR2.cs:325`); content route `GET /parts/{id}/attachments/{attId}/content` (`InventoryCatalogEndpoints.cs:68`).
- No access audit: `docs/audit/event-catalog.md:363-364` lists only `inventory.attachment.added` and `.removed`; other modules write `*.attachment.downloaded` (`event-catalog.md:65,99,210`).
- The WOM-26 safety panel does not carry SDS (not found by `sds` or `SdsFileId` in the safety item code, `WorkOrderSafetyPanel.cs`).
- Operator and Driver has no `inventory.view` (`TenantProvisioning.cs:75`), so the parts-panel route would refuse that role.
- Parts relate to storerooms and bins only; PEN-40 gives locations custom fields, not a use-area link (`LocationFields.cs`).

SAF findings (G4 SAF-64 section 4, plus this writer):
- SAF-64a: F1 says the work order safety panel shows the sheet; the sheet is on the parts panel. Resolved: the panel gets a "Safety data sheets" section over the work order's hazardous part lines.
- SAF-64b: "area where each chemical is used": no link exists. Resolved: `app.part.sds_use_area_ids` (see Design).
- SAF-64c (writer): the content route needs `inventory.view`; Operator and Driver lack it. S22 forbids a baseline role change, so the panel route reuses the panel's own read right and the gap is reported (Design, RS).
- SAF-64d (writer): the "no barrier" test is the licensee's; the product records access and states that on screen.

## Design

- Columns (additive; one new migration, number assigned at build): `app.part_attachment.revision_label text null` (1 to 40 characters, sheet revision), `app.part_attachment.received_on date null`, `app.part.sds_use_area_ids uuid[] NOT NULL DEFAULT '{}'` (location nodes where the chemical is used; each id checked by the service against `location_node` of the same org, so RLS applies; no FK on array elements; if the Developer prefers a join table that is a disclosed addition). A superseded sheet keeps its own label and date.
- Endpoints: existing `GET /parts/{id}/attachments/{attId}/content` (inventory.view) now writes the access audit row before streaming and accepts optional `workOrderId` and `surface` (`safety_panel`, `parts_panel`, `area_list`); new `GET /work-orders/{id}/safety/sds` (workorders.view, site scoped) lists the hazardous part lines with current sheet id, revision label and date received; new `GET /work-orders/{id}/safety/sds/{attId}/content` (workorders.view) streams the sheet for a part on that work order with the same audit row; new `PATCH /parts/{id}/attachments/{attId}/sds-details` (inventory.edit) sets revision label and received date; new `PUT /parts/{id}/sds-use-areas` (inventory.edit); new `GET /inventory/sds/areas/{locationNodeId}` (inventory.view) returns the per-area list (chemical, current sheet, revision, received on).
- Access audit (Addendum S20, "view audited, never blocked"): event `inventory.sds.opened` (new) in the same transaction as the content read; payload part id, attachment id, revision label, work order id when present, surface, site; actor kind included by the audit writer. There is no extra sign-in, no confirmation dialog and no permission beyond the read right; if the audit store itself fails the request returns 500 and streams nothing (a fault, not a barrier).
- Tap count: the pack rule value `sds.max_taps` is read through `IRuleValues`, set with a practitioner (no value shipped; Open question 9 of F1 section 7). The Playwright test measures taps from the safety panel to the open sheet against the configured value (fixture value 2).
- Report: a report definition `rw_sds_access` over the audit events of `inventory.sds.opened` with filters date range, part, area, user, work order; run and export through the existing report runner (`reports.view`, `reports.export`).
- Printable list: the area list page `/inventory/sds/areas/{id}/print` renders the list with a footer "Backup list. The licensee decides whether this meets the no-barrier test."; each print writes `inventory.sds.list_printed` (new).
- Other audit events (new): `inventory.sds.updated` (revision label, received date or use areas changed); existing `inventory.attachment.added` stays.
- Retention record types: `part_attachment` follows `part` as built; audit rows follow the audit retention. No new type.
- Screens: Safety panel section (extension of the WOM-26 panel); SDS list by area (print page); Part SDS details and use areas (extension of the part detail, `inventory.edit`).
- Isolation: all routes RLS tenant scoped; a part, attachment or location of another org answers 404.
- RS: audit (access rows), roles (the Operator and Driver read gap, no baseline change), isolation.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Rosalie Thibodeaux [SME]: gloves on, one hand, phone: open from the panel in as few taps as the practitioner sets, no sign-in prompt in the way.
- Gwendolyn Hebert [SME]: the sheet stays tied to the stock item (INV-04); the area list is what she hands to the line if the system is down.

## Acceptance

### SAF-64-AC1: The panel shows the sheet with no extra barrier and records the access

- **Given** Alpha, work order WO-2210 at Plant 1 (America/Chicago) with part line "Isopropyl alcohol 99%" flagged hazardous, current sheet revision label "2026-C" received 2027-01-15, `sds.max_taps` set to 2, and technician Sam Reyes signed in on a 390 x 844 phone viewport
- **When** Sam opens the work order, the safety panel, and taps the sheet on 2027-03-08 at 07:42 local
- **Then** the sheet opens within 2 taps with no sign-in prompt or confirmation, and one audit row `inventory.sds.opened` exists with Sam, the part, revision label "2026-C", work order WO-2210, surface `safety_panel`, 2027-03-08 07:42 America/Chicago

### SAF-64-AC2: A missing or superseded sheet never blocks work (negative)

- **Given** WO-2211 with a hazardous part that has no sheet, and a part whose sheet revision "2025-A" was superseded by "2026-C"
- **When** Sam opens the safety panel for each
- **Then** the first shows "No safety data sheet on file for this chemical" and the work order can still be started; the second shows only the current sheet "2026-C" (the history is visible only to `inventory.edit` holders); neither answers an error or a blocking dialog

### SAF-64-AC3: Printable list per area and the access report

- **Given** use area "Paint Booth" set on three chemicals and the access rows of AC1
- **When** Gwen Hebert (`inventory.view`) opens `/inventory/sds/areas/{Paint Booth}/print`, and Dana Ortiz runs `rw_sds_access` for 2027-03-01 to 2027-03-31 and exports it
- **Then** the list shows the three chemicals with current sheet, revision label and date received, an empty area shows "No chemicals recorded for this area", the print writes `inventory.sds.list_printed`, and the report shows the AC1 row with user, time in site-local time and work order; a user without `reports.view` gets 403

### SAF-64-AC4: Tenant isolation with negative control

- **Given** a part, sheet and area of Alpha, and an Administrator of Bravo
- **When** Bravo calls `GET /parts/{id}/attachments/{attId}/content`, `GET /inventory/sds/areas/{id}` and the access report
- **Then** the content and area routes answer 404 with the same body as an unknown id, the report shows no Alpha row; NC1 Gwen reads the Alpha sheet (200) and NC2 Gwen sets a use area (200)

### SAF-64-AC5: Audit in the same transaction

- **Given** the content read of AC1 with the audit writer forced to fail
- **When** Sam taps the sheet
- **Then** the response is 500 and no bytes are streamed; with the writer working the read returns the sheet and the row is committed with it; a use area change writes `inventory.sds.updated` in the same transaction as the part update

### SAF-64-AC6: Role gap is reported, not hidden

- **Given** an Operator and Driver user at Plant 1 and a work order with a hazardous part line
- **When** the user opens the safety panel
- **Then** the panel read is by `workorders.view`; if the role lacks it the test records the gap in the build notes and the answer is 403 (no baseline role change, S22); the Administrator grants the right through a role template

## Deferred

- Offline copy of the sheet ("offline with 1b"): rides the Run 8 offline document marks (`M202`) and the native app; Addendum S28 limits native changes to the permit gate and the procedure view. Owner: the Run 8 client half. The printable per-area list is the licensee's backup meanwhile.
- SAF-63 PPE item register: deferred (Addendum S29).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Owed human checks: the two-tap access and device behaviour (F548). AC6 uses the shipped Entry Supervisor grant; the Operator/Driver panel-read gap is carried as Tier 2 (F919).
