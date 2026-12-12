---
id: FLT-39
title: "Failed components open work, follow-up records link to the original, valid through only when every component passes"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-39 (F4-E), FG7; F4 open question 8; grounding G3 (FLT-39, headline 1)"
tag: PARTIAL
decisions: ["Run 13 Addendum FL16", "Run 13 Addendum FL15", "Run 13 Addendum FL1", "Run 13 Addendum FL28", "PEN-42", "D30"]
owner-overlap: "WOM-14 (failed step follow-up, not used; corrective hook used), WOM-30 (not used), PEN-42 (derived validity, M100), FLT-35 (PM completion), FLT-36 (report), FLT-38 (summary), FLT-42 (return gate), FLT-52 (R4 board)"
screens: ["Pack record detail (existing: follow-up action, linked set panel)", "Asset detail validity panel (existing: not passed state)"]
components: []
---

# FLT-39 - Failed components and "valid through"

## Requirement

**Failed components and "valid through".** A report with a failed component does not set the vehicle's inspection to valid. The failed component opens a work order (WOM-14) and the vehicle shows "annual inspection: not passed". After repair, a follow-up inspection record (new, linked to the original) records the pass of that component; the original report is never edited. The vehicle's "valid through" date is derived only when every component has a passing result in the latest set of linked records. **CORE GAP FG7** (a derived validity date from record content is not a core item).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.17(c) (each component must have passed within the preceding 12 months); 396.21(a)(5); CORE WOM-14, WOM-30; SME:TB, WF

Open question (F4 file): Can a failed component be re-inspected and added to the same report, or must it be a new report? (counsel, fleet person)

## Grounding

Tag: PARTIAL. REUSE: the corrective work order hook, links with an ended date, the derived validity table and reminders (FG7 built). NET-NEW: component entries and linked sets as derivation input, one derivation code, the "not passed" badge.

- Corrective work order from a pack record: `POST /pack-records/{id}/corrective-work-orders` (`Api/Endpoints/PackRecordEndpoints.cs:76`, `PackRecordService.CreateCorrectiveWorkOrderAsync :301-346`) through `ICorrectiveWorkOrders` (`Work.Contracts/GenerationContracts.cs:51`, `Work/WorkOrderCorrectiveFromRecord.cs`, `Hosting/WorkRegistration.cs:47`), then a `work_order` link; refused 409 `record_sealed` on a closed or locked record (`PackRecordService.cs:316-322`).
- Follow-up link to the original: `pack_record_link` kind `pack_record` with `ended` columns (M113:29,44); the original is never edited (addenda only after lock).
- Derived validity (PEN-42): `ValidityDeriver` (`Scheduling/ValidityDeriver.cs`), table `app.derived_validity` (M100, `SchemaCatalogExtras :511`), codes `inspection_hard_max`, `end_of_month_plus_months`, `performed_plus_days`, `requires_all_passed` (`AllPassed`, `:92-107`), supersede-never-edit rows (`tg_derived_validity_frozen`), route `GET /assets/{id}/validity`, reminders `ValidityReminders` (`app.reminder_log` item type `derived_validity`, `AssetR6NoticeTypes.ValidityDue`); events `assets.validity.derived|superseded|skipped|reminded` (`Assets.Contracts/AssetR6Contracts.cs:11-14`).
- Limits found: `AllPassed` reads only the layout's choice fields offering "pass" (`:92-107`), so component entries are ignored and a follow-up is a different record; derivation reads one record (`FromPackRecordAsync :62-90`); the code list is fixed ("D30: no other derivation exists"); the record must be closed with a field named exactly `performed_on` and an asset (`PerformedField :40`, `:63`).
- A tracker `Failed` state exists (`InspectionStates`) but no vehicle badge reads it.

F4- findings:
- F4-FLT-39a: F4 FG7 is stale (built by PEN-42); the gap is narrower (entries, linked sets, one derivation).
- F4-FLT-39b: F4 "the failed component opens a WO (WOM-14)": WOM-14 is a checklist step on-fail follow-up (`ChecklistOnFail.FollowUp`); for a pack record the hook is `ICorrectiveWorkOrders`, called inside the signing transaction here because a locked record refuses a later corrective order.
- F4-FLT-39c: the open question "new report or same report" is answered by working default: a new linked follow-up record; the original stays (counsel can change it).

## Design

- Failed components at signing: the signing transaction (FLT-37) creates the corrective work orders through `ICorrectiveWorkOrders` (setting `failed_component_work_orders` as pack data: `per_report` default, one work order with a `work_order_step` per failed component; or `per_component`), links them role `corrective`, and then locks. The person is the actor; no rule or AI creates them. Work order type from a pack list, nature `repair` (FLT-19), no priority set by the inspector.
- Follow-up record: a new `periodic_inspection_report` with `report_kind` follow_up, created from the original (`POST /pack-records` then `POST /pack-records/{id}/links` kind `pack_record`, role `follow_up_of`; the role value is added to the link role list, widening a CHECK if one exists; new migration, number assigned at build), seeded with one entry per component that did not pass, same signer rules, same lock. A follow-up may list only component keys that exist in the root set (422 `component_not_in_original`). Follow-ups of follow-ups chain.
- Derivation `earliest_component_plus_months` (additive code in `ValidityDeriver.Derivations`, widening the `app.derived_validity` derivation CHECK if present): rule data `assets.validity.periodic_inspection_report` through the existing `ruleSets` manifest key: `derivation`, `months: 12`, `performed_field: inspection_date`, `component_entry_kind: component`, `pass_value: pass`, `linked_role: follow_up_of`, `lead_days: 30`. Rule: gather the root report and every linked follow-up; per `component_key` take the latest result by record date; the set passes only when every latest result is pass; valid through = earliest of those passing dates plus 12 months (`SiteDateMath.AddMonths`, PD23, site-local). On a passing set a derived row is written (supersede never edit); the same date is the performed date for the PM completion of FLT-35 (guard `all_components_pass`).
- "Annual inspection: not passed": `GET /assets/{id}/validity` (`assets.view`) returns state `not_passed` while the latest set has a failed component and no later pass; the asset detail validity panel shows it. No hold or out-of-service is created by this state.
- Triggers: `IPackRecordLifecycle.ClosedAsync` on signing of any record of the set; row order by committed signing time, a concurrent pair of follow-ups is derived from the committed set at each close.
- Audit (same transaction): new `records.periodic.failure_orders_created` (record id, count, work order ids), `records.periodic.followup_linked` (follow-up id, original id, role); reused `assets.validity.derived`, `assets.validity.superseded`, `records.packrecord.created`, `records.packsignature.signed`. Retention: none new (links follow the record types). RS (signatures, audit): the original report is never edited; links carry actor and time.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: a truck with one failed component is not "valid through" anything; the board and the sticker must agree on that.
- Walter Fontaine [SME]: a follow-up that rewrites the original is the tampering case; the chain of linked records, each signed, is the evidence [INF].

## Acceptance

### FLT-39-AC1: a failed component sets nothing valid and opens work (source acceptance)
- **Given** a report for TRK-101 dated 2027-03-02 with components "Service brakes", "Steering", "Tires", "Lighting", where "Tires" is `fail`
- **When** Luis Ortega signs it
- **Then** no derived validity row exists, the asset shows "annual inspection: not passed", one work order is opened with a step "Tires" (setting `per_report`), `records.periodic.failure_orders_created` is written, and the PM is not completed

### FLT-39-AC2: the follow-up completes the set and derives valid through
- **Given** the failed report and a signed follow-up dated 2027-03-20 where "Tires" is `pass`
- **When** the follow-up is signed
- **Then** every component's latest result is pass, valid through is 2028-03-02 (earliest passing date 2027-03-02 plus 12 months, not 2028-03-20), `assets.validity.derived` is written, the PM completes with performed date 2027-03-02, and the original report is unchanged

### FLT-39-AC3: a second failure keeps the vehicle not passed; the chain continues
- **Given** a follow-up dated 2027-03-25 where "Tires" fails again, then a second follow-up dated 2027-04-02 where "Tires" passes
- **When** each is signed in turn
- **Then** after the first the state stays `not_passed` with no derived row; after the second the set passes and valid through is 2028-03-02

### FLT-39-AC4: the original cannot be edited and a follow-up cannot name an unknown component (negative)
- **Given** the original report and a follow-up that lists component key "Wipers" which is not in the original
- **When** a user edits the original's "Tires" result, and the follow-up is saved
- **Then** the edit is refused 409 `record_sealed_regulated`; the follow-up is refused 422 `component_not_in_original`

### FLT-39-AC5: concurrent follow-ups derive from the committed set (concurrency)
- **Given** two follow-ups for different failed components of the same original, signed in two sessions at the same moment
- **When** both transactions commit
- **Then** the final derived row reflects both passes (one superseded row at most), valid through uses the earliest passing date, and there is no duplicate open derived row

### FLT-39-AC6: isolation with negative control
- **Given** Alpha's reports and validity rows, a user of organization Bravo and an Alpha user outside Depot North
- **When** each calls `GET /assets/{id}/validity` and links a follow-up to the original
- **Then** both get 404 with the same body as an unknown id; negative control NC1 (Alpha user reads validity, sees 2028-03-02) and NC2 (Alpha inspector signs a follow-up, 200)

### FLT-39-AC7: audit and atomic order creation
- **Given** a report with one failed component
- **When** the audit writer fails during signing in a test
- **Then** no signature, lock or work order exists; on success the failure-orders and followup-linked events are written from the same transactions as their changes

## Deferred

None.
