---
id: FLT-42
title: "Overdue regulated items at return to service: warn with reason, block for public-road vehicles"
module: "Pack B Fleet (FLT)"
priority: Must
phase: run13
slice: "F4"
round: "R3"
status: Resolved
source: "F4 file row FLT-42 (F4-E); F4 section 6 item 3; grounding G3 (FLT-42, headline 5)"
tag: PARTIAL
decisions: ["FLD4", "Run 13 Addendum FL19", "Run 13 Addendum FL23", "Run 13 Addendum FL3", "Run 13 Addendum FL28", "PD1", "D4a", "Run 12 Addendum S38"]
owner-overlap: "WOM-47 (out of service), PMS-14 (overdue regulated list through an interface, never built), D4a, PEN-37 (hold, not a return to service), FLT-35 and FLT-20 (the PMs), FLT-49 (roadside clock, R4), FLT-56 (operates-on-public-roads flag, R1)"
screens: ["Work order closeout and return-to-service panel (existing wo-verify)", "Asset return readiness (existing)"]
components: []
---

# FLT-42 - Annual inspection due while out of service

## Requirement

**Annual inspection due while out of service.** The periodic inspection PM keeps running while the vehicle is held or out of service (PD1; the shop visit is often when the inspection happens). The return-to-service screen lists the vehicle's overdue regulated items (inspection, bus test, open roadside certification) before the status can be set back. **Default: warn, require a reason, notify the supervisor; a per-vehicle setting "operates on public roads" turns the warning into a block with no override**, because the source says a motor carrier must not use a commercial motor vehicle without a documented passing inspection within the preceding 12 months, and whether a given vehicle is subject to that is for the customer. Extension point: WOM-47, PMS-14, D4a.

Priority (F4 file): Must (Pack-1) warn; Should (Pack-1) block option

Source (F4 file): REG [V] 396.17(c); CORE PMS-14, WOM-47, D4a; PD1; SME:TB, MD, RT

Open question (F4 file): Terrence: block by default. Marcus and Rosalie: warn (section 6, item 3). Orchestrator to rule (FLD4)

## Grounding

Tag: PARTIAL. REUSE: the PM keeps running (PD1), overdue notices, the light hold (PEN-37), the gate interface and its call sites, the gate-override notice pattern. NET-NEW: the overdue-items list, a warn outcome, flag-driven block mode.

- PM keeps running while out of service: regulated PMs are exempt from auto-suspend (`PmGenerator.cs:182-190`, `PmGeneratorR4.cs` condition `outOfService && !p.Regulated && !p.KeepRunning`, `docs/requirements/entries/PEN-12.md:36`); overdue notice `Scheduling/ReminderService.cs:32,166-181`.
- Gate: `IReturnToServiceGate` (`Assets.Contracts/EquipmentR12Contracts.cs:79`, impl `Assets/EquipmentR12.cs:183-330`), called from `AssetService.cs:38` and `CloseoutService.cs:47`; pure rule `ReturnToServiceGateRules.Decide` has three checks and no warn outcome (`EquipmentR12Rules.cs:109-125`); data from the class item (`idle_rule_set`, `return_confirmation_template`, `EquipmentR12.cs:~176-182`); only the qualification requirement rows read a flag (`SubjectFlag`, `EquipmentR12.cs:~196`).
- The overdue list is a literal: `OverduePmNotAvailable = "Not available yet"` (`Work/CloseoutService.cs:59,172`; UI `frontend/.../wo-verify.ts:80`); the PMS-14 entry says the overdue list is supplied "through an interface" (`docs/requirements/entries/PMS-14.md:36`) and it was never built. `GET /assets/{id}/return-readiness` (`AssetEndpoints.cs:67`) returns tiers and confirmations only.
- Warn with reason and supervisor notice exists elsewhere: `Work/WorkOrderNotices.cs:93 GateOverrideAsync`, notification type `work_order_gate_override` (D4a).
- No per-asset overdue-regulated read exists (not found by "OverdueRegulated", "overdue_regulated", "return-readiness" beyond the route).

F4- findings:
- F4-FLT-42a: F4 "PMS-14 ... D4a" as an extension point: the PMS-14 interface was never built; this entry builds the reader.
- F4-FLT-42b: F4 FLD4 ("warn, reason, supervisor notice; block for public-road vehicles") is not what Run 12's gate does (refuse only); the warn mode is additive.
- F4-FLT-42c: a hold from a DVIR defect (PEN-37) is not a return to service and is not touched here.

## Design

- `IOverdueRegulatedReader` (new, `Scheduling.Contracts`, implemented in Scheduling): for one asset returns items `{kind: pm | inspection | clock, name, due_local_date, hard_max_local_date, days_overdue, ref_id, past_hard_max}` from (a) PM instances of regulated PMs whose effective due date is before today in the site time zone (periodic inspection, bus test), (b) tracker `inspection_instance` rows due or overdue, (c) regulated `work_order_clock` rows in breach for the asset's records (open roadside certification clock, FLT-49, R4). It fills `CloseoutView.OverdueRegulatedPm` (the literal "Not available yet" is deleted) and `GET /assets/{id}/return-readiness` (`assets.view`).
- Gate: `ReturnToServiceGateRules.Decide` gains a `warn_items` outcome; the gate reads the reader when the class item names `overdue_regulated_gate` (data, with `block_when_flag: operates_on_public_roads`). Warn mode (default): the existing status-change request and the closeout return-to-service request accept an optional `overdueRegulatedReason` (10 to 1000 characters); without it the answer is 409 `overdue_regulated_reason_required` listing the items; with it the change proceeds, the items as evaluated at submit are stored with the reason, and the supervisor notice goes through the notifier (pack notification type `fleet.return_with_overdue`, `audience_role` supervisor, Addendum FL23). Block mode: a vehicle carrying the protected flag `operates_on_public_roads` (R1, FLT-56) with any overdue item is refused 409 `return_blocked_overdue_regulated` listing the items, no override, for any role. Block clears only when the items are completed.
- PD1 (REUSE, verified): no new code keeps the periodic PM and bus test running while the vehicle is held or out of service.
- Pack data: flag `operates_on_public_roads` (R1), class item keys, notification type `fleet.return_with_overdue`. Screens: the existing closeout panel lists the overdue items with a reason box (warn) or a block message; no novel design.
- Audit (same transaction as the status change): new `assets.returntoservice.warned` (asset, items, reason, supervisor notified); reused `assets.returntoservice.refused` (block, with code), `assets.returntoservice.gate_passed`. Retention: none new. RS (roles, audit): block has no override; reason and items are audited; the flag is protected (FL3).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Rosalie Thibodeaux [SME]: a yard-only truck does not need a block; a block on a vehicle the customer knows is exempt gets worked around with a borrowed login [INF].
- Terrence Boudreaux [SME]: whether a vehicle is on public roads is the customer's call; for those that are, a truck with no passing inspection must not go back with a click.

## Acceptance

### FLT-42-AC1: warn, reason, supervisor notice (source acceptance)
- **Given** TRK-101 out of service since 2027-11-20, periodic PM hard maximum and due date 2027-12-15, not flagged `operates_on_public_roads`, Depot North (America/Chicago)
- **When** on 2027-12-20 a technician sets it back to service from the closeout panel
- **Then** the panel lists "Periodic inspection, due 2027-12-15, 5 days overdue"; the request without a reason is refused 409 `overdue_regulated_reason_required`; with reason "Inspection booked 2027-12-22 at Pelican Truck Repair" it proceeds, the supervisor is notified, and `assets.returntoservice.warned` records items and reason

### FLT-42-AC2: block with no override for a public-road vehicle (negative)
- **Given** TRK-205 with the flag `operates_on_public_roads` and a bus test hard maximum 2027-12-10, out of service
- **When** an administrator tries to set it back to service on 2027-12-20 with a reason
- **Then** the answer is 409 `return_blocked_overdue_regulated` listing the bus test; no override exists for any role; `assets.returntoservice.refused` is written; after the bus test is signed (FLT-20) the return succeeds

### FLT-42-AC3: the clock keeps running while out of service (PD1)
- **Given** TRK-101's PM instance while out of service from 2027-11-20
- **When** the PM job and the reminder job run on 2027-12-16
- **Then** the instance is not suspended, the overdue notice goes out, and the item appears in the list of AC1

### FLT-42-AC4: all three sources appear, the placeholder is gone
- **Given** a vehicle with an overdue periodic inspection, an overdue bus test and a breached roadside certification clock
- **When** `GET /assets/{id}/return-readiness` and the closeout view are read
- **Then** three items of kinds pm, pm and clock are returned, and a structural test finds no "Not available yet" literal in `CloseoutService` or `wo-verify`

### FLT-42-AC5: the list is re-evaluated at submit (concurrency)
- **Given** a list read at 09:00 showing the bus test overdue and the bus test signed at 09:05
- **When** the return-to-service request with a reason is submitted at 09:10
- **Then** the server stores the items as evaluated at submit (none), the notice is not sent for a cleared item, and a block-mode vehicle returns with no refusal

### FLT-42-AC6: isolation with negative control
- **Given** Alpha's vehicles, a user of organization Bravo and an Alpha user outside Depot North
- **When** each reads return-readiness and submits a return for TRK-101
- **Then** both get 404 with the same body as an unknown id and no audit row; negative control NC1 (Alpha user reads the list) and NC2 (Alpha technician returns a vehicle with no overdue items, 200)

### FLT-42-AC7: the warn audit is atomic
- **Given** a return with a reason
- **When** the audit writer fails in a test
- **Then** the vehicle stays out of service and no notice is sent

## Deferred

None. The open roadside certification clock (FLT-49) is built in R4; the reader reads regulated clocks generically, so it shows that item when R4 lands.
