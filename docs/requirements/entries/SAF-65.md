---
id: SAF-65
title: "Privacy of incident records"
module: "Pack A Safety (SAF, Module F1)"
priority: "Must (Pack-1)"
phase: run12
slice: "F1"
round: "R6"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-65; core gap G13 (record-type or field-level visibility); PLT-16, PLT-22; PEN-32"
tag: PARTIAL
decisions: ["Run 12 Addendum S1", "Run 12 Addendum S5", "Run 12 Addendum S21", "Run 12 Addendum S22", "Run 12 Addendum S24", "Run 12 Addendum S26", "Run 12 Addendum S30"]
owner-overlap: "PEN-32 record visibility, SAF-11 incident log, SAF-66, SAF-67, SAF-69 packet, SAF-70 dashboard, PLT-22 audit"
screens: []
components: []
---

# SAF-65 - Privacy of incident records

## Requirement

Full source row text (verbatim):

| SAF-65 | **Privacy of incident records.** Incident records are visible only to a safety role, the site supervisor and the people with permission for that site. Medical detail is not asked for by default; free text is length-capped and not shown in lists, notifications or exports to general users. Every view of the full record by a non-owner is audited. Extension point: PLT-16, PLT-22, PLT-31. **CORE GAP G13** (record-type or field-level visibility). | Must (Pack-1) | CORE PLT-16, PLT-22; SME:WF, IB; INF | Counsel: health and employee-privacy rules. This row has had no legal review |

## Grounding

Tag: PARTIAL (G5). REUSE: the PEN-32 visibility seam (`app.visibility_rule`, `IRecordVisibility`, hidden types and fields, 404 for a hidden type, counts and filters exclude it, audit viewer and packets exclude hidden records). NET-NEW: seeding rules from pack content, a read audit, a list-level suppression of free text, the Safety Coordinator role.

Evidence (G5; paths relative to C:\REPOS\Wrenchwell_run12):
- Seam built: `app.visibility_rule` (`backend/src/Wrenchwell.Data/Migrations/Sql/M097_PeopleAccessPackFlags.sql:87`), `IRecordVisibility` with `HiddenTypesAsync`, `HiddenFieldsAsync`, `HiddenTypesForAsync`, `HiddenFieldsForAsync` (`Wrenchwell.Modules.Access.Contracts/VisibilityContracts.cs:39-52`), events `access.visibilityrule.created/updated/retired` (`:12-14`).
- List reads honour the seam (`PackRecordService.cs:394-418`); audit viewer and audit packet exclude hidden records (`Wrenchwell.Data/PackAuditVisibility.cs:23-40`; `ExportService.cs:287-292`); single-record export follows it (`ExportService.cs:152-157`, `R7PackRecordHooks.cs:74-76`).
- Not found: rule seeding from pack content; `PackContentMaterializer.cs:43-85` reads no `visibility_rules` key.
- Not found: any audit on a pack record read; PEN-32 rules that a refused read writes none (`PEN-32.md` Audit paragraph); no `viewed` event in `docs/audit/event-catalog.md`.
- `ListAsync` returns `PackRecordView` with `Fields` (`PackRecordService.cs:394`), so free text appears in lists unless the layout marks it.
- No baseline safety role (`BaselineRoles`, `TenancyContracts.cs:126-136`, eight roles).

SAF findings (G5 SAF-65 section 4, plus this writer):
- SAF-65a: "Extension point: PLT-16, PLT-22, PLT-31": PLT-31 is CSV import and export; the audit export rows are PLT-24 and PLT-41 (Addendum premise 9). This entry cites PLT-24 and PLT-41.
- SAF-65b: "safety role, the site supervisor and the people with permission for that site" mixes a role rule with the site rule. Resolved: the rule names two roles (Safety Coordinator template, Supervisor) and site scoping applies as for every pack record; "people with permission for that site" are those holding the Safety Coordinator template instantiated for that site (S22).
- SAF-65c: "every view by a non-owner is audited" has no event; PEN-32's no-audit-on-refusal rule still holds for refused reads.
- SAF-65d (writer): the visibility seam subjects Auditor and Administrator to the rule (PEN-32, SAF-K4-15), so an Administrator without the template cannot read incidents; recorded as intended.
- SAF-65e (writer): "owner" needs a rule attribute; `owner_visible` (additive boolean on `app.visibility_rule`, default false) lets the creator read their own record; if the shipped rule row already has an equivalent the Developer uses it.

## Design

- Manifest key `visibility_rules` (S1) read by `PackContentMaterializer` at pack switch-on: for record type `safety_incident` a rule "visible to roles Safety Coordinator and Supervisor, owner visible" and field rules marking `what_happened`, `immediate_action`, `people_involved`, `findings` as hidden for every role not in that set. Role names resolve by code through a roles-by-name lookup; an unknown role in the manifest is a load error naming the role. Seeding audits `access.visibilityrule.created` (existing) and is idempotent on (record type, role).
- List suppression: layout attribute `detail_only` (SAF-11) makes `GET /pack-records` omit those fields for everyone; only `GET /pack-records/{id}` returns them. List filters on those fields answer 422 `unknown_field` (`VisibilityCodes.UnknownField`).
- Notifications carry no free text (SAF-11 design, S26 type `safety_incident_reported`); recipients are filtered through `IRecordVisibility.HiddenTypesForAsync`.
- Exports: single-record export, audit packet (SAF-69), complete tenant export and the audit viewer honour the seam; the Auditor and Administrator exports omit the incident rows and addenda unless the user passes the rule.
- Read audit: additive column `rules.record_type.audit_reads boolean NOT NULL DEFAULT false` (one new migration, number assigned at build), set true by the manifest layout for `safety_incident`. When true, `GET /pack-records/{id}` by a user other than `created_by` writes `records.packrecord.viewed` (new, three segments) in the same transaction before returning the body; payload record id, record type, site, `via` (`ui`, `export`, `packet`). The owner's own read and list reads write nothing. A refused read (404) writes nothing (PEN-32). If the audit write fails the read fails with 500 and no body.
- Medical detail: no field is defined (SAF-11); a structural test pins the field list.
- Role: the Safety Coordinator role template (S22) is the named role; instantiate per site by an Administrator (`users.administer`, existing).
- Retention: audit rows follow the audit retention; no new record type.
- Screens: none new.
- RS: isolation, audit (read audit), export, roles, privacy (counsel question on health and employee-privacy rules recorded, S30).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the person who reports must not be exposed by the system; limit by record type, not by a per-field remember-to-hide.
- Imani Broussard [SME]: a hidden type must answer exactly like a missing one, or the 404 itself discloses that an incident exists.
- Priya Nair [SME]: the Administrator being subject to the rule surprises people; say it in the admin message when the rule is seeded.

## Acceptance

### SAF-65-AC1: Visible only to the named roles at the site

- **Given** Alpha with `safety_incidents` on, incident INC-0007 at Plant 2 (created by Dana Ortiz, Safety Coordinator at Plant 2), Supervisor Lee Park at Plant 2, Supervisor Mo Diaz at Plant 1 only, Technician Sam Reyes, and Administrator Alex Chen without the Safety Coordinator template
- **When** each calls `GET /pack-records/{id}` on 2027-05-13
- **Then** Dana (owner) and Lee get 200 with the full record; Mo, Sam and Alex get 404 with the same body as an unknown id, and `GET /pack-records?type=safety_incident` shows INC-0007 to Dana and Lee only, with counts that exclude it for the others

### SAF-65-AC2: Free text is not in lists, notifications or exports to general users

- **Given** INC-0007 with what_happened "Press cycled during die change", Lee (permitted) and Auditor Rae Singh (not permitted)
- **When** Lee lists incidents, the notification `safety_incident_reported` is built, Rae runs the audit packet export and Lee runs the single-record export
- **Then** Lee's list row has no `what_happened`, `immediate_action`, `people_involved` or `findings`; the notification payload has record id, type label, site and severity label only; Rae's export contains no INC-0007 row, addendum or audit trail row for it; Lee's single-record export contains the full record and writes `records.packrecord.viewed` with `via` `export`

### SAF-65-AC3: Every full view by a non-owner is audited (negative for the owner)

- **Given** INC-0007 created by Dana
- **When** Lee opens the detail at 2027-05-13 10:30 America/New_York, Dana opens her own record, and Sam tries to open it
- **Then** exactly one `records.packrecord.viewed` row exists (Lee, `via` `ui`, 10:30 site-local, record id and type, site Plant 2); Dana's read and Sam's refused read (404) write no row; list reads write no row

### SAF-65-AC4: Tenant isolation with negative control

- **Given** INC-0007 in Alpha, an Administrator of Bravo (own `visibility_rules` seeded for Bravo's own pack) and an Alpha user at Plant 1
- **When** each calls `GET /pack-records/{id}`, the audit viewer filtered by the record id, and the viewed-audit report
- **Then** all answer 404 or show no row, with no Alpha audit rows visible; NC1 Lee reads INC-0007 (200) and NC2 Dana, who passes the rule and holds audit view, sees the `viewed` row of AC3 in the Alpha audit viewer (200), proving the 404 comes from the guard

### SAF-65-AC5: Audit failure blocks the read (same transaction)

- **Given** INC-0007 and the audit writer forced to fail
- **When** Lee opens the detail
- **Then** the response is 500 with no record body and no `viewed` row exists; with the writer working the body and the row commit together

### SAF-65-AC6: Seeding and the role lookup

- **Given** a pack manifest `visibility_rules` naming role "Safety Coordinator" and a second manifest naming "Safety Chief" that no template defines
- **When** each is loaded and switched on for an organization
- **Then** the first creates the rule rows once (a second load creates none) and audits `access.visibilityrule.created`; the second fails the load with the message naming "Safety Chief" and registers nothing

## Out of scope here

Health and employee-privacy legal review (counsel, S30). Aggregate counts to leaders who may not view the type (SAF-70 open question).

## Resolution (Run 12 R6)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters G ff1d466d and H 2f960be2 before R6 (red tests f7bfa927, 53b96ac7); red tests by the QA Engineer subagent before the code 3573b52b; code e7ace2fc (part A: PPE, SDS, retention, no automation; M129), a81330a4 (part B: incidents, privacy, investigation, field report, audit packet, dashboard; M130), 5499232c (screens); E2E 00c56d10; R6b defect fixes red-first 7fe9dc47 then 95feecb3.
- Suites: whole INT/Run12 954/954 at the part B head, then R6ScreenReads 4/4, R6bFix 15/15, Run12.R6* 130/130, siblings 182 + 122 + 240 + 96; unit 2701/2701; structural sweep green (1904 in 16 shards at the R6b head, Run12RoundR6Tests 57/57); frontend 2321 + amended fixtures green; E2E run12-r6 3/3 + slowmo with 0 unexpected failed requests, rerun after R6b with no workarounds green, regressions run12-r1..r5, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- RS incident privacy: unknown-id 404 for every non-viewer (Administrator included), detail-only fields kept out of lists, notices and exports, every non-owner read audited (F957), audit viewer privacy filter (F949, F948); owner view read-only with no panels (F1016, F1022).
