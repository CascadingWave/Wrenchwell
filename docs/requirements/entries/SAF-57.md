---
id: SAF-57
title: "Powered industrial truck pre-use checklist"
module: "Pack A Safety (SAF, Module F1)"
priority: Must
phase: run12
slice: "F1"
round: "R4"
status: Resolved
source: "Business_Requirements\\cmms-business-requirements-F1-safety-pack.md row SAF-57 (Must, Pack-1); CORE PMS-23, PD17; related gaps G18 (closed, see SAF-58)"
tag: PARTIAL
decisions: ["Run 12 Addendum S19", "Run 12 Addendum S1", "Run 12 Addendum S22", "Run 12 Addendum S27", "SFD7 (Pack-1)", "PEN-43", "PMS-23"]
owner-overlap: "SAF-58 (OOS refusal), SAF-36 (operator), WOM-47 (out of service), PMS-23 (pre-use tier), WOM-41 and PLT-53 (Operator role), PEN-43 (attached checklist), SAF-05 (limits set the same status)"
screens: []
components: []
---

# SAF-57 - Powered industrial truck pre-use checklist

## Requirement

Full source text of the row (verbatim, all cells):

| SAF-57 | **Powered industrial truck pre-use checklist.** A template (items authored and owned by the licensee; the pack ships a short starter skeleton) is attached to the truck asset class. A truck is examined **before being placed in service, at least daily; after each shift where trucks run round the clock** (per source 1910.178(q)(7)). The operator (Operator role, WOM-41, PLT-53) completes the one-screen check. Any failed item creates a defect work order and sets the truck out of service (WOM-47) with a reason. Starter skeleton items are limited to topics the source names (exhaust sparks or flame, overheating) plus "other defect". The check is not replaced by a monthly or annual item. Extension point: PMS-23, WOM-47, PLT-53, WOM-41. | Must (Pack-1) | REG [V] 1910.178(q)(1), (q)(7), (q)(8), (q)(9); CORE PMS-23, PD17; SME:RT, WF | Practitioner (safety person or fleet person) to confirm one-screen check, PD17 |

## Grounding

Tag: PARTIAL (G4). REUSE: the pre-use tier (PMS-23) with one screen, stamped user and time, no work order unless a defect, one defect work order, one check per use day, Operator submit right. NET-NEW: a failed item sets the asset out of service with a reason, per-shift recurrence, the starter skeleton delivered as pack data.

Evidence (from G4, lines re-checked at build):
- `InspectionService.SubmitPreuseAsync` stamps `SubmittedBy`/`SubmittedAt` and creates the `InspectionPreuseCheck`: `backend/src/Wrenchwell.Modules.Scheduling/InspectionService.cs:~732-815`.
- `DefectOrderAsync` creates exactly one corrective order on any failed item: `InspectionService.cs:~886-896`.
- Per-day rule text "This check was for another day; a missed day is never filled in later": `InspectionService.cs:~758`.
- Operator holds `checklists.execute` and `assets.view`: `TenantProvisioning.cs:74-76`; mobile route `/mobile/preuse` at `InspectionEndpoints.cs:45`.
- Attachment by asset class or flag: `checklist_template_attachment` (`target_kind` includes `pack_flag`), PEN-43 (M100).
- OOS is explicit today only: `CloseoutOutOfService.OutOfServiceAsync` (`backend/src/Wrenchwell.Modules.Work/CloseoutOutOfService.cs:25`) needs a work order and workorders rights; the `on_fail` CHECK is at `M037_Checklists.sql:238`.
- Manifest has no `checklist_templates` key: `PackContentMaterializer.cs:43,60,80-85` (S1 adds it, R1).

SAF findings for this row (G4, all kept):
- F1: "any failed item ... sets the truck out of service with a reason": only the defect work order is automatic today. Fixed here by design.
- F2: "after each shift ... round the clock": PMS-23 means "per use day in the site calendar" (PMS-23 entry); a shift needs a second PM or the PEN-02 hour clock.
- F3: "starter skeleton shipped by the pack" has no delivery path until the S1 manifest key exists.

## Design

Data (pack, S1): manifest key `checklist_templates` carries template `ww_safety.truck_preuse_starter` (kind `inspection_preuse`, attached to asset class `powered_industrial_truck` through `checklist_template_attachment`). Starter items, marked "starter, review by your safety person": "Exhaust: sparks or flame", "Overheating", "Other defect". Every item has `on_fail = out_of_service`. No monthly or annual item is shipped; no standards text.

Core change (additive, no pack branch): the step setting `on_fail` accepts a new value `out_of_service` (CHECK widening at `M037:238`, new migration, number assigned at build). On submit, when any item with `on_fail = out_of_service` fails, `SubmitPreuseAsync` (and the PEN-43 attached-checklist pass path) in one transaction (a) creates the single defect work order through `DefectOrderAsync`, (b) calls the existing out-of-service service with that work order and a reason text built from the failed item ("Failed pre-use: <item label>"), actor = the submitter (human), recording `asset_status_event`. The service call is internal, so the Operator needs no `workorders` verb and no new verb is added. If the asset is already out of service the call is skipped (no second episode); the defect work order is still created and linked to the open episode.

Per shift: pack data also ships the same template as a second, inactive PM definition `ww_safety.truck_preuse_per_shift`; a site that runs round the clock enables it per truck class through the existing PM create route (`scheduling.create`), so each truck gets one check per use day per PM. Build must verify that the per-day uniqueness is keyed per PM (M047:43 is "one pm_instance per asset" per schedule); if not, the keying is widened additively. Recorded as open question 1 in the spec.

Endpoints reused: pre-use submit route (`checklists.execute`, idempotent by `X-Client-Operation-Id`), `GET` PM and template admin routes (existing). No new route.

Audit: `assets.outofservice.set_by_check` (payload source `preuse`, work order id, item label) written in the same transaction as the status event and the defect work order; the existing pre-use and work order events stay. Retention: asset_status_event and inspection records follow their existing record types; no new record type. Thin admin screens: none (the template and PM lists exist). Protected attributes: none; the template content is licensee data, never written by AI (S27, SFD4).

RS: roles (an Operator, who lacks `workorders` rights, now causes a status change through a defined internal path), audit.

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: one screen, big pass and fail targets; a fail must not ask for a second form, the reason is built from the item she tapped.
- Terrence Boudreaux [SME]: a fail that does not take the truck out of service is the common failure in fleets; the status must change in the same tap, and the per-shift case must not need a second app.

## Acceptance

### SAF-57-AC1: failed item sets the truck out of service with a reason
- **Given** site Plant 1 (time zone America/Chicago), truck T-014 of class powered industrial truck in service, the starter pre-use template attached, and operator Luc Arceneaux holding the Operator role
- **When** on 2027-03-08 at 06:10 local Luc submits the check with "Overheating" failed and the rest passed
- **Then** one defect work order exists for T-014, the asset status is out of service with reason "Failed pre-use: Overheating", the status event names Luc as actor, and the check is stamped 2027-03-08 06:10 America/Chicago

### SAF-57-AC2: passed check changes nothing (negative)
- **Given** the same truck in service
- **When** Luc submits all items passed on 2027-03-09
- **Then** no work order and no status event are created; submitting a second check for the same use day answers 409 "A check was already submitted for this use day", and a check dated 2027-03-08 sent on 2027-03-10 is refused with the existing text "This check was for another day; a missed day is never filled in later"

### SAF-57-AC3: tenant isolation with negative control
- **Given** T-014 of organization Alpha and an organization Bravo operator and an Alpha operator whose sites exclude Plant 1
- **When** each calls the pre-use submit for T-014
- **Then** both get 404 with the same body as an unknown asset and no row, work order or status event appears; negative control NC1 is the Plant 1 operator getting 200, NC2 is Alpha's admin reading the check

### SAF-57-AC4: audit in the same transaction
- **Given** the failed submission of AC1 and a second case where the audit writer is forced to fail
- **When** each is submitted
- **Then** the first leaves one `assets.outofservice.set_by_check` row with source `preuse`; in the second no check, no work order and no status change exists (all rolled back)

### SAF-57-AC5: idempotency and concurrency
- **Given** two operators scanning T-014 and `X-Client-Operation-Id` 0192f0bb-5700-7000-8000-000000000001 on Luc's request
- **When** Luc's request is sent twice (flaky mobile signal) and a second operator submits a failing check in the same minute
- **Then** Luc's retry returns the same check (200), one out-of-service episode exists, the second operator's check creates its own defect work order linked to the open episode and does not start a second episode

### SAF-57-AC6: skeleton shipped as data, round-the-clock site
- **Given** pack install in a new organization, and a site with `ww_safety.truck_preuse_per_shift` enabled
- **When** an administrator opens the template list and a truck is used on shifts starting 2027-03-08 06:00 and 18:00
- **Then** the starter template lists exactly three items (two named topics plus "other defect") marked "starter, review by your safety person", and the truck receives two checks that use day, one per PM

## Deferred

None. Practitioner confirmation of the one-screen check and PD17 stays an owed human check (S30).

## Resolution (Run 12 R4)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters C 25ef506e and D c41db3a0 before R4; schema d566a97b (M124), M125 in 94279116, M126 in 6ee1b691; red tests by the QA Engineer subagent before the code 6eefa6ff, dd927c89, 236dc70d; code 94279116 (equipment engine), 9258ed37 (UI and mobile banner), 51e3ac33 (R4b basis and evaluation kept), 6ee1b691 (pre-use race at root cause), R4c defect fixes; E2E f1dbe714.
- Suites: unit 2548; integration whole INT/Run12 603/603 at the R4 build plus R4b 10/10, R4c 18/18, siblings 399 + 95 + 241 + 329; R4PreUseTests looped 10x green after the race fix; structural sweep green; frontend 2232/2232; mobile 936 passed; E2E run12-r4 3/3 + slowmo and run12-r1/r2/r3, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Owed human check: the operator pre-use and scan banner on a real device (S28). Operator/Driver use the mobile pre-use path (the web pre-use route needs scheduling.view). The orchestrator closes after merge.
