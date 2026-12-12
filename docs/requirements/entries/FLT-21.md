---
id: FLT-21
title: "Vehicle file retention with two clocks: the later of one year per record and six months after disposal"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-21 (F4-C), FG1; F4 open question 1; grounding G3 (FLT-21)"
tag: PARTIAL
decisions: ["FLD5", "Run 13 Addendum FL6", "Run 13 Addendum FL5", "Run 13 Addendum FL28", "Run 13 Addendum FL26", "PEN-16", "D10a"]
owner-overlap: "PLT-23 and WOM-49 (retention registry), PEN-15 and PEN-16 (floor and anchors, M090), FLT-17 (disposal date, R1), FLT-22 (defaults), FLT-47 (qualification anchor, R4), FLT-51 (file after disposal, R4)"
screens: ["Retention policies (existing admin screen, new clock-slot column)"]
components: []
---

# FLT-21 - Vehicle file retention, two clocks

## Requirement

**Vehicle file retention, two clocks.** The maintenance records the source requires are kept where the vehicle is housed or maintained for 1 year, and for 6 months after the vehicle leaves the carrier's control. The pack models this as: each record is kept at least 1 year from its date; and the whole vehicle file is kept until 6 months after the disposal date (FLT-17); the later of the two applies. While a vehicle is in service, the file has no end date. The reading of the source sentence is [INF]; counsel confirms. The "housed or maintained" site is a field on the vehicle (FLT-52 lists it). Extension point: PLT-23, WOM-49. **CORE GAP FG1** (core retention counts from a record's own date, not from another record's event).

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.3(c); CORE WOM-49, PLT-23, AST-15; PR03 4.9; SME:TB, WF

Open question (F4 file): Read of 396.3(c): 1 year per record plus 6 months after leaving control, or 1 year after leaving control plus 6 months? (counsel)

## Grounding

Tag: PARTIAL. REUSE: the retention registry, anchors `own_event | later_of | linked_record_event`, the `asset.disposed` source, "missing anchor waits unstamped and is never purgeable", longest-of-all evaluation, legal hold and delete block. NET-NEW: a second clock per record type, anchored stamping for core record types, a class filter, the pack path to add a policy to an already registered core type.

- Registry and anchors: `rules.record_type`, `rules.retention_policy` scope `platform_default | pack_default | org_override`, unique `(org_id, record_type_id, scope, version)` (`M006_...generated.sql:144,350`); anchor columns `anchor_event_b`, `anchor_link_relation`, `anchor_link_relation_b` (`M090_RetentionFloorAnchors.sql:16-24`); sources `Available = [Closed, Created, PackRecordClosed, PackRecordSigned, AssetRetired, AssetDisposed, PermitCancelled]` (`Retention/RetentionAnchors.cs:32`); relations `pack_record.asset`, `work_order.asset` (`:36-38`); `asset.disposed` reads `Asset.DisposalDate` (`:96-97`).
- Missing anchor means no end date: `RetentionAnchors.cs:11-13`, `RetentionService.cs:728` returns `Missing`; evaluation takes the longest of all applicable policies (`RetentionService.cs:725-748`); never eligible is `DateOnly.MaxValue` (`:85`); no DELETE route and `rules.tg_guard_retention_delete`.
- One period per policy: `later_of` is `anchor = max(dateA, dateB)` then one `period_value` (`RetentionService.cs:734-741`), and `ApplicableAsync` keeps one latest version per `(Scope, OrgId)` (`:80`), so "12 months from the record" and "6 months from disposal" cannot both live on one type today.
- Core types refused: an anchored policy on a type with no pack code is refused (`RetentionService.cs:258-262`); the stamping pass reads `app.pack_record` only (`AnchoredRecordsAsync :757-766`, used `:779,:837`); a pack cannot add a `pack_default` to a registered core type (`RecordTypesPackHandler`: `if (latest is null) ... continue;`, `Retention/PackContentHandlers.cs:47-50`). Core maintenance types: `work_order`, `inspection_record`, `inspection_instance`, `work_order_attachment` (`system-seed.json:199-246`). Relation `work_order.asset` is registered but nothing stamps a work order with it.

F4- findings:
- F4-FLT-21a: the F4 gap text "core retention counts from a record's own date, not from another record's event" is out of date: `asset.disposed` with relation `pack_record.asset` exists (PEN-16, M090). The real gaps are the second period, core record types, and a field-date anchor.
- F4-FLT-21b: F4 "kept at least 1 year from its date" for the work order maps to type `work_order` (event `closed`, regulated), which cannot take the pack anchor today.
- F4-FLT-21c: the FLD5 reading (1 year per record, 6 months after disposal, later of the two) is computable only after the second clock and the core-type pass are built here.

## Design

- Second clock as a slot (Addendum FL6 "later_of with two periods", realised as two policy slots so that the existing evaluation "longest of all applicable" yields the later): additive column `rules.retention_policy.clock_slot smallint not null default 1` (CHECK 1 to 2), part of the unique index and of the `ApplicableAsync` grouping. Additive column `applies_to_class_code text null` on the policy (class tree, subclasses included, so a policy on `work_order` applies only to work orders whose asset is in class `vehicle`; data, not pack-id code). New migration(s), numbers assigned at build.
- Core types: new pack manifest key `retention_policies` (handler beside `RecordTypesPackHandler`) lets a pack add a `pack_default` policy to a registered record type that has no pack code; the `retention_policy` read in `RetentionService` is widened accordingly. Shipped policies: for `work_order`, `inspection_record`, `inspection_instance` (class `vehicle`) and the pack types `bus_exit_test` (FLT-20) and, from R4, `vehicle_file_record`: slot 1 anchor own event (`closed` for work orders and inspections; field date `occurred_at` for pack types), period 12 months, source citation `396.3(c)`; slot 2 anchor `asset.disposed` through relation `work_order.asset` or `pack_record.asset`, period 6 months. `work_order_attachment` follows its work order through the existing `follows` column (the Developer verifies it is registered so). Both slots `purge: false`.
- Stamping: the Worker pass `AnchoredRecordsAsync` is generalised with a table-to-relation map (additive, code list: `app.work_order`, `app.inspection_record`, `app.inspection_instance`, plus `app.pack_record`) and stamps each slot independently; a slot whose anchor is missing stays unstamped. Stamp storage is the existing one for pack records; G3 did not read its shape, so if it cannot carry a core table row the one new table is `rules.retention_anchor_stamp` (org_id, id, record_type_id, record_id, clock_slot, anchor_event, anchor_date, stamped_at; composite PK, UNIQUE (org_id, record_type_id, record_id, clock_slot), FORCE RLS, no DELETE grant, table-registration exemption "derived or cache", `SchemaCatalogExtras` row, isolation class with NC1 and NC2). The Developer confirms at build; this entry states the default.
- Dates: month arithmetic uses `DateOnly.AddMonths` (clamps to the month end, `RetentionService.cs:98-106`); the anchor date of a datetime field is its site-local date.
- Service and Worker: the existing retention pass (daily, per organization, `OrganizationJobs.cs`), idempotent; no new job. "Housed or maintained" site: optional vehicle class attribute `records_site` (site reference) in the class item of FLT-12 (R1); shown on the file and board and used by FLT-38 for the entity address; it does not change retention.
- Endpoints (existing): retention policy list and effective view `GET /retention/policies`, `GET /retention/records/{type}/{id}` (area `retention.view`), floor acknowledgment `POST /retention/policies` (`retention.edit`, PEN-15 path). Legal hold `/holds` unchanged.
- Audit (same transaction): new `records.retention.anchor_stamped` (record type, record id, slot, anchor event, anchor date; first stamp only), `records.retention.core_policy_added` (pack content load of a policy onto a core type); existing `legal_hold.placed`. Retention record type: none new (policies are rules data). RS (retention): FLD5 reading, counsel confirms (open question 1 recorded in the rulings register, not asked); the floor can only be lowered with the Run 12 acknowledgment (FLT-22).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: keep the two clocks apart; a truck sold in March must still produce its file in October, and a truck in service has no end date [INF].
- Walter Fontaine [SME]: an end date that is computed and shown beside the record is the proof; a record with no anchor must say "no end date", never "expired".

## Acceptance

### FLT-21-AC1: the later of the two clocks applies (source acceptance)
- **Given** work order WO-2027-0388 on vehicle TRK-101 (class vehicle) closed 2027-03-10, vehicle disposed 2028-09-15
- **When** the retention pass runs on 2028-09-16
- **Then** slot 1 ends 2028-03-10, slot 2 ends 2029-03-15, the effective end date is 2029-03-15 and the record is not eligible before it; while the vehicle is in service (disposal date empty) the record shows "no end date" and is never eligible

### FLT-21-AC2: the record clock wins when disposal is early; month-end clamp
- **Given** the same work order and a vehicle disposed 2027-06-01, and a second vehicle TRK-102 disposed 2028-08-31 whose work order closed 2027-02-01
- **When** the pass evaluates both
- **Then** the first ends 2028-03-10 (slot 2 would end 2027-12-01, the later is slot 1); the second ends 2029-02-28 (slot 2 is 2028-08-31 plus 6 months, clamped; slot 1 is 2028-02-01)

### FLT-21-AC3: a core type accepts the policy, a non-vehicle record is untouched
- **Given** the pack load of a `retention_policies` item for `work_order` with a slot 2 anchor on relation `work_order.asset` and class `vehicle`, and a work order on a pump asset
- **When** the manifest is loaded and the pass runs
- **Then** the policy is accepted and `records.retention.core_policy_added` is written; the pump's work order is not stamped by it; and a policy for `work_order` whose slot 2 has no relation is refused 422 `anchor_relation_required`

### FLT-21-AC4: the record cannot be deleted or purged inside retention (negative)
- **Given** an eligible-after-2029-03-15 work order and a legal hold placed by an administrator on TRK-101's file
- **When** a user attempts to delete the row as `ww_app`, and an administrator tries to create a purge policy for `work_order`
- **Then** the delete is refused by `tg_reject_delete` (WW002), the purge policy is refused because the type cannot be purged, and the hold keeps the records after 2029-03-15

### FLT-21-AC5: isolation with negative control
- **Given** Alpha's stamped work orders, an administrator of organization Bravo, and an Alpha user outside the work order's site
- **When** each reads the effective retention of WO-2027-0388
- **Then** both get 404 with the same body as an unknown id; negative control NC1 (Alpha administrator reads, sees slot 1 and slot 2) and NC2 (Alpha administrator places a hold, 200); if `rules.retention_anchor_stamp` is built, its isolation class carries NC1 and NC2

### FLT-21-AC6: stamping is audited and idempotent
- **Given** the pass has stamped WO-2027-0388 slot 1 on 2027-03-11
- **When** the pass runs again, and the vehicle's disposal date is set on 2028-09-15 and the pass runs a third time
- **Then** the rerun writes no second stamp and no second audit row; the third run stamps slot 2 once with `records.retention.anchor_stamped` from the same transaction as the stamp; a forced audit-writer failure leaves no stamp

## Deferred

None. The 396.3(c) reading is recorded for counsel (F4 open question 1), not asked.
