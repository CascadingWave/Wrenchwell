---
id: SAF-44
title: "Open lockout alert at completion"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-44 (Should, Pack-2; DEC D4; REG 1910.147(e); SME:WF, RT); no CG id; grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S26", "S27", "SFD5", "D4"]
owner-overlap: "SAF-37, SAF-39, SAF-42 (sweep family), SAF-70 (dashboard tile, R6), WOM-27 and domain rule 5 (D4), CloseoutService"
screens: ["Open lockouts list (records/lockout, filter open)"]
components: []
---

# SAF-44 - Open lockout alert at completion

## Requirement

Full source text (verbatim, F1 file row SAF-44):

> **Open lockout alert at completion.** If a work order is marked Completed or Closed while a lockout record on it is open, the work order is **not blocked** (D4). Instead the supervisor is alerted, the lockout stays on the open-lockout list, and a removal must be recorded before the record can be closed.

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: PARTIAL. REUSE: the never-block rule, the notifier, escalation, the Worker sweep pattern. NET-NEW: the open-lockout condition and list, a record area for escalation.

- No closeout observer exists: `CloseoutService.CloseRoundAsync` (`Wrenchwell.Modules.Work/CloseoutService.cs:761`) calls no hook; D4 is domain rule 5 (`docs/podium/domain-rules.md:16`; `WorkOrderPermits.cs:18`; `CloseoutService.cs:193`). Closeout code is not changed.
- Flag-not-block precedent: `FlagPermitExpiredOfflineAsync` writes `workorders.permit.expired_offline` and never blocks (`CloseoutService.cs:195-206`, call `:314`).
- Alert plumbing: `INotifier` (`NotificationContracts.cs:29`), emergency types unsilenced by quiet hours (`Notifier.cs:96`), escalation rules per type (`TemplateAndEscalationServices.cs:110`). `EscalationService.RecordAreas` maps no `pack_record` (`:114-122`), so an escalated copy would not reveal the record.
- Event-started review tasks cover only the 7 allow-listed events (`ClockEventCodes.AuditEventOf`, `ClockRun9Contracts.cs:192-201`), none about a related record, so a sweep is used.
- Completed is `workorders.workorder.completed` (allow-listed); Closed writes `workorders.workorder.sealed` (`CloseoutService.cs:796`; `CloseoutContracts.cs:270`). The lockout record is not a sealed child, so it can be written after Closed (the entry table has no `tg_work_order_child_sealed`).
- PackSwitch blockers do not count an open lockout (`PackSwitchService.cs:209-222`).

SAF findings: "marked Completed or Closed" is two moments; the sweep treats both as the condition. "A removal must be recorded before the record can be closed" is the close guard of SAF-39, not a work order rule.

## Design

- Worker job `OpenLockoutJobs.RunInScopeAsync(scopes, org, ct)` (Retention module with a read of work order status through a Work Contracts interface; one line in `OrganizationJobs.cs`; every cycle; idempotent). Condition: `lockout_record` rows with status not `closed` whose linked work order (`pack_record_link` kind `work_order`) has status Completed or Closed. Action: `INotifier` type `lockout_open_at_completion` (manifest, S26) to the supervisors of the record's site and Safety Coordinator holders, `DedupeKey` `lockout_open_at_completion:{recordId}:{siteLocalDate}` (one notice per record per site-local day while open), plus audit `records.lockoutrecord.open_at_completion` (system actor, no record change).
- No change to closeout code or its tests (D4); a structural test asserts `CloseoutService` has no reference to lockout types.
- `EscalationService.RecordAreas` gains `pack_record` (area `pack_records`) so escalated copies show the record only to holders of `pack_records.view` at the site; additive.
- Open-lockout list: `GET /lockout-records/open?siteId=` (area `pack_records`, verb view; site scoped; hidden-type rule applied) returns open records with work order status, devices still applied, responsible person; it is also the source for the SAF-70 tile (R6).
- Removal is required before the record closes through the SAF-39 close guard; the work order itself is never blocked (D4).
- Audit: `records.lockoutrecord.open_at_completion`. System actor only notifies (S27).
- Thin screen: the lockout list with an "Open" filter and a column "Work order is Completed" (existing list pattern).
- RS: audit, isolation (sweep under RLS per organization, list site scoped).

## SME lens notes

- Walter Fontaine [SME]: a finished job with a lock still on a machine is the exact failure the rule guards against; the alert must reach a supervisor the same day.
- Rosalie Thibodeaux [SME]: the work order must still close; a blocked close sends people to paper.

## Acceptance

### SAF-44-AC1: alert on Completed, work order not blocked

- **Given** open lockout LR-0007 on WO-1042 at Plant 1 (America/Chicago), device T-044 still `applied`, Carla Mendes (Supervisor) and Dev Patel (Safety Coordinator)
- **When** WO-1042 is marked Completed at 2027-03-08 15:10 local (21:10Z) and the sweep runs at 21:15Z
- **Then** the Completed transition succeeded, Carla and Dev each get one `lockout_open_at_completion` notice with key `lockout_open_at_completion:LR-0007:2027-03-08`, `records.lockoutrecord.open_at_completion` is written, and LR-0007 is on `GET /lockout-records/open`

### SAF-44-AC2: Closed work order, record still writable

- **Given** WO-1042 moved to Closed at 2027-03-09 08:00 local with LR-0007 still open
- **When** Ben Okafor removes T-044 at 08:30 and the record is closed by Carla
- **Then** the work order close succeeded earlier, the removal is accepted although the order is Closed, `records.packrecord.closed` is written, and the record leaves the open list

### SAF-44-AC3: closing the record needs the removal (negative)

- **Given** LR-0007 with T-044 `applied`
- **When** Carla sets the record to closed
- **Then** 409 `close_requirements_open` ("Device T-044 is still applied.") and the record stays open on the list

### SAF-44-AC4: no duplicate within a day, new notice next day

- **Given** the alert of AC1 and the lockout still open
- **When** the sweep runs again at 22:00Z on 2027-03-08 and at 2027-03-09 14:00Z
- **Then** no second notice on 2027-03-08, and one new notice with key ending `2027-03-09` on the next local day

### SAF-44-AC5: tenant and site isolation with negative control

- **Given** LR-0007 at Plant 1, a Bravo administrator, an Alpha supervisor at Plant 2
- **When** each calls `GET /lockout-records/open`, and the sweep runs for Bravo
- **Then** neither sees LR-0007 (empty list; the record id is 404) and Bravo receives no notice about it; negative control NC1: Carla at Plant 1 sees it (200); NC2: Alpha's sweep notifies Carla only

### SAF-44-AC6: D4 holds in code (structural)

- **Given** the source tree
- **When** the structural test scans `CloseoutService.cs` and the work order state code
- **Then** neither references lockout records, the lockout sweep or the open-lockout list, and the closeout test suite is unchanged

### SAF-44-AC7: audit written with the notice

- **Given** the sweep and a forced audit failure for one record
- **When** the sweep runs
- **Then** that record gets no notice and no audit row (next cycle retries); other records are unaffected

## Deferred

- None. The SAF-70 tile over this list is built by R6.

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.

