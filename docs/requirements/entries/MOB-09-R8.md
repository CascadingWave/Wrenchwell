---
id: MOB-09-R8
title: "Field-ownership map as rule data, conflict records and planner resolution (offline use)"
module: "Mobile and offline (MOB) - conflicts"
priority: Must
phase: run8
slice: "WS-B"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-E-mobile-and-offline.md line 24 (MOB-09); Addendum 4.5, D11, D12, G8, S11; closed entry MOB-09 (Run 3); docs/work-orders/field-ownership.md; Runs/Run8/scope.md sections 1, 2, 4; Wrenchwell_Run8_Architecture_Addendum_v1.md"
parent: "MOB-09 (closed in Run 3 for 1a: design and server side). This entry is the 1b offline use: ownership map consumed by the app and server, conflict store, notices. The Run 3 entry is not edited."
decisions: ["Addendum D11", "Addendum D12", "Addendum D14", "R8-18"]
owner-overlap: "MOB-09 (Run 3), MR8-15 (quarantine), MR8-18 (app side), MR8-21 (planner screen), WOM-30 (addenda)"
screens: ["scr-dev-conflicts", "scr-mob-conflict"]
components: ["field-ownership rule data", "sync_conflict", "POST /mobile/sync/conflicts", "GET /sync-conflicts", "POST /sync-conflicts/{id}/resolve", "changes-feed notices"]
---

# MOB-09-R8 - Field-ownership map as rule data, conflict records and planner resolution (offline use)

## Requirement

Full source text (MOB-09, cmms-business-requirements-E-mobile-and-offline.md line 24): "**Field ownership for conflicts:** technician-owned fields (time, notes, photos, readings, completion data, signatures) are never overwritten by office edits; office-owned fields (assignment, priority, schedule) take the server value with a notice to the technician; if both change the same field, the planner sees a conflict to resolve. **Office correction path:** when a technician-owned value is wrong, an office user with permission files a **logged correction** (the original value kept, a reason recorded, shown to the technician), never a silent overwrite. **Quarantine:** queued work that arrives from a user who was deactivated (PLT-15) or whose device was revoked (PLT-62) while offline is **held in quarantine**, not applied, until an administrator accepts or rejects each item with a reason; the decision is logged. **1a:** design and server side only (conflict and correction rules in the API); no offline use in the first release"

REUSE: `row_version` with the 412 `ConcurrencyException` (optional `current` record), 409 `use_addendum` on closed orders, existing correction routes. NET-NEW: the ownership map as rule data (technician-owned: time, notes, photos, readings, step and completion data, signatures, part usage; office-owned: assignment, priority, schedule, due date, site, asset assignment, work type) read by server and app; table `app.sync_conflict` (record type and id, field, device value, server value, raised_by, device, status open, resolved_server, resolved_device, resolved_merged, resolved_by, reason); endpoints to raise (own ops only), list and resolve (planner with `work_orders.edit` at the record's site). Rules per Addendum 4.5: office-owned changed on the server wins with a notice in the changes feed; technician facts are inserted rows and never overwrite; a step result on a stale rowVersion becomes a conflict, never auto-resubmitted; closed while offline becomes a conflict, never an automatic addendum; both sides changed the same field raises a planner conflict; a logged office correction (original kept, reason, shown to the technician) arrives through the existing routes.

Screens: scr-dev-conflicts, scr-mob-conflict. Round R2, workstream B.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Marcus Delacroix [SME]: two people changing priority must produce a conflict I can see, never last-write-wins.
- Rosalie Thibodeaux [SME]: tell me in one plain line what the planner changed.
- Walter Fontaine [SME]: original values stay, reasons are recorded, who decided is logged.

## Acceptance

### MOB-09-R8-AC1: Office-owned wins with a notice

- **Given** the planner raised priority from Normal to High while the technician was offline (technician did not touch priority)
- **When** the technician syncs
- **Then** the server value stays, the changes feed returns a notice "Priority changed by the planner at 14:05: High", and the technician's own entries are untouched

### MOB-09-R8-AC2: Same field changed by both

- **Given** the technician proposed priority Low offline and the planner set it to High
- **When** the op is applied
- **Then** a sync_conflict row is raised with both values, the planner resolves it on scr-dev-conflicts with a reason, `mobile.conflict.resolved` is audited and the technician is notified of the outcome

### MOB-09-R8-AC3: Stale step result is a conflict

- **Given** a step result sent with rowVersion 4 while the server is at 6
- **When** the op is applied
- **Then** 412 is mapped to a conflict carrying device and server values, nothing is overwritten, and the op is not resubmitted until the technician chooses

### MOB-09-R8-AC4: Closed while offline

- **Given** a time entry queued for a work order that was closed meanwhile
- **When** it is applied
- **Then** 409 use_addendum becomes a conflict "closed while you were offline"; no addendum is created automatically and the entry stays on the device

### MOB-09-R8-AC5: Access to resolve (negative)

- **Given** a Technician and a planner without access to the record's site, and organization B
- **When** each tries to resolve a conflict
- **Then** 403, 404 and 404 respectively

## Out of scope here

App screens for choosing (MR8-18). Logged correction route itself (exists, Run 3).

## Test notes

integration: each rule row. api: 403/404. isolation: MR8-23. unit (mobile): ownership map consumption.

REOPENED (Developer, 2026-11-13, end-to-end wiring audit K8-85, Runs/Run8/work/audit_e2e_wiring.md): one or more acceptance criteria are LOGIC-ONLY - the rule is built and tested against mocks, but a hop of the real path (screen reachability, native capture, file I/O, network call or server route) is missing. The audit names each AC and the missing hop. The earlier Resolution block stays as history; this entry is Open until the wiring round closes it.

## Gate 4 evidence check (2026-11-13)

Status stays **Open** (Gate 4 rule: every AC proven live through the real screens; Jest only where a browser cannot reach; device checks owed).
- Proven: AC2 PROVEN-LIVE (w4a-conflicts.spec.ts W4a-1: Keep mine with a reason raises the server conflict with both values, the planner resolves on scr-dev-conflicts with a reason, the phone shows "Resolved by the planner" + the reason - w4adev/w4a-conflicts-1.log, -2.log, w5bdev/regress-w3w4a.log; the live conflict is on STATUS because the device has no priority op; the mobile.conflict.resolved audit is asserted by backend W4aConflictDecisionTests, K8-97); AC3 PROVEN-LIVE (same spec: a stale rowVersion answered 412 parks as a conflict and nothing is resubmitted until the person chooses - shown on a status transition; the step-result 412 server half in R2SyncServerTests); AC5 PROVEN-JEST (backend integration, server-only access: R2SyncServerTests "MOB-09-R8-AC5" 403/404/404; r2_green*.log).
- NOT-PROVEN AC1: the planner notice "Priority changed by the planner at 14:05: High" exists only as a pure function (conflict/ownership.ts officeNotice, Jest); the changes feed sends no notice and no screen shows one.
- NOT-PROVEN AC4: the live "closed while you were offline" proof is a CLOSEOUT answered 409 wo_sealed (w1-refusal-routing); a queued TIME ENTRY answered 409 use_addendum on a closed order is proven by Jest only (w1-refusal-409.test.tsx), and a browser can reach it.

## Resolution (Gate 4, 2026-11-14)

Status Open -> **Resolved** (register K8-129). Every acceptance criterion has the evidence below. Rule: Scott's Gate 4 rule (K8-87; gate4_evidence.md header) - every AC proved live or end to end through the real screens, Jest only where a browser cannot reach, backend integration only for a server-only AC, device-only checks marked owed, never faked. Disposition markers: "verified live"; "verified (integration, server-only AC)"; "verified (test deliverable)" for a harness/suite AC whose deliverable is the test; "resolved, device-owed: <reason>" for a half only a real phone build can show.

Paths are under Runs/Run8/work/. Live: regression/20261114-0357/10-e2e-mobile.log is the Gate 4 full regression on the phone web export (head 242e3a9; 90 passed, 3 failed, 3 skipped - the three failures and the offline-time skip were fixed or set up and rerun green, one spec at a time, in dev_scratch/k8127/, register K8-127). "[n/96]" is the test's line in that log. Integration: regression/20261114-0357/02-Integration.log (5187/5241 at 242e3a9; none of the 54 failures is in a class named below - all 54 are explained in K8-124..K8-126 and the failed classes rerun 362/362 in regression/20261114-0357/11-rerun-failed-classes.log); structural 1052/1052 at 47b49f3 (regression/20261114-0357/12-structural-47b49f3.log).

- MOB-09-R8-AC1: w6e2-ledger.spec.ts "E2-09 MOB-09-R8-AC1: the planner raises the priority while the technician is offline - the server value stays and a notice shows" passed [86/96] - **verified live**.
- MOB-09-R8-AC2: w4a-conflicts.spec.ts "W4a-1 MOB-09-R8-AC2 / MR8-18-AC1: Keep mine with a reason reaches the planner, the planner resolves on scr-dev-conflicts, the phone shows the decision" passed [34/96] (the live conflict is on status, ruling K8-107 (5)); the mobile.conflict.resolved audit by W4aConflictDecisionTests in the full integration run - **verified live**.
- MOB-09-R8-AC3: the same W4a-1 [34/96] and W4a-2 [35/96]: a stale rowVersion answered 412 parks as a conflict and nothing is resubmitted until the person chooses (ruling K8-107 (5)); the step-result 412 server half in R2SyncServerTests - **verified live**.
- MOB-09-R8-AC4: w6e2-ledger.spec.ts "E2-08 MOB-09-R8-AC4 / MR8-02-AC4: a time entry queued offline on an order closed meanwhile - REAL 409 use_addendum - is a \"closed while you were offline\" conflict, no addendum, kept" passed [85/96] - **verified live**.
- MOB-09-R8-AC5: R2SyncServerTests "MOB-09-R8-AC5" (403/404/404) green in the full integration run - **verified (integration, server-only AC)**.
