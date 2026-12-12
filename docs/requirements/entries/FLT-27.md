---
id: FLT-27
title: "Defects open work orders on the vehicle, driver never sets priority"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R2"
status: Resolved
source: "F4 file row FLT-27 (F4-D); grounding G2 (FLT-27)"
tag: PARTIAL
decisions: ["FLD1", "Addendum FL11", "Addendum FL2", "WOM-08"]
owner-overlap: "FLT-23, FLT-28, FLT-30 (hold per defect), WOM-01, WOM-03 (types), WOM-08 (safety flag), WOM-14, SAF-66 (corrective pattern)"
screens: []
components: []
---

# FLT-27 - Defects open work orders

## Requirement

**Defects open work.** Each defect on a DVIR creates a work order task on the vehicle (a setting chooses one work order per report with a task per defect, or one work order per defect), linked to the report, with the default type from a pack list. The work order carries the vehicle's safety flag rules (WOM-08, A9). The driver does not decide priority; a shop reviewer sets it. A defect category in the brakes, steering, tires, coupling or wheels group is flagged "review first" (a display aid only; not a legal classification). Extension point: WOM-01, WOM-14, WOM-03, WOM-08.

Priority (F4 file): Must (Pack-1)

Source (F4 file): REG [V] 396.11(a)(3)(i); CORE WOM-01, WOM-14, WOM-08; SME:TB, MD

Open question (F4 file): none

## Grounding

Tag: PARTIAL. REUSE: corrective work order creation from a check without a person right, links, reviewer-sets-priority, safety flag derivation. NET-NEW: per-defect steps, the one-per-defect option, the review-first display aid, a pack list for the default type.

- Corrective order from a pack record: `POST /pack-records/{id}/corrective-work-orders` (`PackRecordEndpoints.cs:~85`; `CreateCorrectiveWorkOrderAsync` `:~299-345`; `WorkOrderCorrectiveFromRecord.cs:1-40`), type Corrective, source `follow_up`, Draft, needs `pack_records.edit` and `work_orders.create` (the Operator holds neither).
- From a check, no person right: `IInspectionOrders.CreateCorrectiveAsync` called by pre-use `DefectOrderAsync` (`InspectionService.cs:920-927`): priority from the PM (`pm.PriorityId`); the submitter never chooses; source `failed_step`.
- Safety flag derived from the asset flag (`HandWritten/WorkOrders.cs:83`, WOM-08).
- No work-order task entity: children of `app.work_order` include `work_order_step`, `work_order_safety_item` (migration scan); the nearest is `work_order_step`.
- Types are admin-defined (`work_order_type_setting`, WOM-03; `CorrectiveTypeIdAsync`, `WorkOrderCorrectiveFromRecord.cs:20`); a pack can ship values through `config_lists` (`PackConfigLists.cs:26`).

Findings:
- F4-FLT-27-a: "work order task per defect" and "WOM-14 extension point": WOM-14 is a failed step creating a follow-up work order (`docs/requirements/entries/WOM-14.md`); there is no task entity; per-defect tasks are `work_order_step` rows (ruling FL11).
- F4-FLT-27-b: "default type from a pack list": types are admin-defined (WOM-03); the pack supplies a list of type codes, resolved to the organization's types at run time.
- F4-FLT-27-c: "carries the vehicle's safety flag rules (WOM-08, A9)": automatic, no pack work.

## Design

- On create of a signed `fleet_dvir` with at least one `defect` entry, `FleetDvirTypeRules.CreatedAsync` calls the same internal corrective-order routine pre-use uses (`IInspectionOrders.CreateCorrectiveAsync` or a sibling that takes a record link), so the driver needs no work-order right. Mode comes from the site setting `fleet.dvir.work_order_mode` (`per_report` default, or `per_defect`; table `pack_site_setting`, FLT-25 approval path). `per_report`: one work order for the vehicle with one `work_order_step` per defect (text: group, item, description); `per_defect`: one work order per defect.
- Type: config list `dvir work order type` (pack data, items carry `code` and `default`); the code is resolved to the organization's `work_order_type_setting`; an unknown code falls back to the Corrective type and a notice is written to the shop lead's in-app notices. Priority: never from the driver (no request field); the organization's default priority of the type applies and the shop reviewer sets it (existing reviewer path). Safety flag derives from the asset (WOM-08).
- Link: one `pack_record_link` kind `work_order` per order; a defect entry stores the order id (and step id) in its `work_order_ref` field so FLT-28 can read it. Source on the order: the existing value used by pre-use (`failed_step`); a CHECK widening to a new `dvir_defect` value only if build finds no suitable value (additive, as M124 did).
- "Review first": config list `dvir group` carries `review_first` true for service brakes, parking brake, steering mechanism, tires, coupling devices, wheels and rims; the flag is copied to the defect entry as a display aid (badge on lists and the certify screen); no legal classification text, no standards text.
- Audit (same transaction): `fleet.defect.work_order_created` (order id, mode, defect entry ids); the work order's own creation events as built. Retention: no new record type (the order follows work-order retention; the link follows `pack_record`). RS: roles (internal path, no verb granted), audit.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Terrence Boudreaux [SME]: the shop wants one order for a truck with three small defects, and one per defect when different mechanics take them; the setting covers both [INF].
- Marcus Delacroix [SME]: the driver picking priority guarantees every report is "high"; the reviewer decides [INF].

## Acceptance

### FLT-27-AC1: per-report mode, one order with a step per defect (source acceptance)
- **Given** `fleet.dvir.work_order_mode = per_report`, tractor T-114 with safety flag set, driver Jamal Reyes (no work-order right)
- **When** on 2027-03-08 Jamal signs a report with two defects: tires "left front sidewall bulge" and lighting "right marker lamp out"
- **Then** one work order exists on T-114 of the default pack type, linked to the report, with two steps, safety flag carried from the vehicle, status Draft, priority not set by Jamal (the type default), and `fleet.defect.work_order_created` names both defect entries

### FLT-27-AC2: per-defect mode
- **Given** `per_defect` approved for Depot North effective 2027-03-01
- **When** Jamal signs the same two-defect report on 2027-03-09
- **Then** two work orders exist, each linked to the report and to one defect entry, and the report shows both order numbers

### FLT-27-AC3: the driver cannot choose priority or type (negative)
- **Given** a post body carrying `priority = "High"` and `workOrderTypeId` of another type
- **When** Jamal posts the report
- **Then** the unknown fields are refused 422 (or ignored and the response lists what was applied), the order gets the type default and the default priority, and no priority is stored from the body

### FLT-27-AC4: review-first display aid
- **Given** the group list with review_first on tires and off on horn
- **When** a defect in `tires` and a defect in `horn` are reported
- **Then** the tires defect carries the badge "Review first" on the report, the certify list and the work order link, the horn defect does not, and no UI string states a legal category

### FLT-27-AC5: isolation with negative control
- **Given** Alpha's work order created from the report and a user of organization Bravo, and an Alpha user at Depot South only
- **When** each calls `GET /work-orders/{id}` and the report's links
- **Then** both get 404 with the unknown-id body and see no row; negative control NC1 (Alpha shop lead at Depot North reads it, 200) and NC2 (the same lead reads the report links and sees the order)

### FLT-27-AC6: all-or-nothing in one transaction
- **Given** a forced failure of the work-order writer after the report row is written
- **When** Jamal posts the report
- **Then** no report, entry, hold, link or work order is stored and the driver sees a retry message; the same `X-Client-Operation-Id` retried succeeds with exactly one order
