---
id: SAF-42
title: "Shift and personnel change"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-42 (Should, Pack-2; REG 1910.147(f)(4); CORE WOM-53; CORE GAP G10); grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S22", "S26", "S27", "SFD5", "D4", "D6"]
owner-overlap: "WOM-53 (shift handover log, not built; G10), SAF-37, SAF-41, SAF-44 (same sweep family), SAF-34, PEN-26"
screens: ["Lockout record detail (responsible and handover panel)"]
components: []
---

# SAF-42 - Shift and personnel change

## Requirement

Full source text (verbatim, F1 file row SAF-42):

> **Shift and personnel change.** At shift end, every open lockout record must show a named responsible authorized employee. The off-going and on-coming employees acknowledge an orderly transfer on the record. An open lockout with no named responsible person at shift end creates an alert to the supervisor. Extension point: WOM-53 (shift handover log is a Could in core; **CORE GAP G10**; the pack carries its own handover entry if WOM-53 is absent).

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: PARTIAL. REUSE: entry table, notifier, Worker sweep pattern, scoped qualification check. NET-NEW: the shift-end trigger and the handover entries (WOM-53 never built).

- WOM-53 and WOM-35 are not built: no entry file `docs/requirements/entries/WOM-53.md`; AM-20 is wording only ("No table, route or screen for a handover log or outside-vendor work is added in Run 9", `AM-20.md` Design, AC2). Not found by `handover`, `shift_change`, `hand-over` in `backend/src` (only `Run9Clocks.cs:90` and `PlanningAvailability.cs:173`). G10 stays open; the shipped fallback in the F1 text ("the pack carries its own handover entry") is what is built.
- Shift data that exists in code: `app.person_availability` weekly pattern per person, "end before start = a night shift" (`M053:269`; `PlanningAvailability.cs:173`); no site shift table (G5). Ruling S16 fixes the source of shift end as the site calendar.
- Worker sweep pattern: `TimedEntryReminderJobs` and the one-line registration in `OrganizationJobs.cs:36-60`; `INotifier` with `DedupeKey` (`NotificationContracts.cs:29-33`).
- Reassign pattern: withdraw with reason then assign (`WithdrawAsync`, `RecordSigning.cs:534-549`).

SAF findings: (1) G10 says WOM-53 "depends": it was not built in Run 9 (K5, AM-20), so the pack carries its own entries; (2) "at shift end" has no definition in the product beyond a person's availability pattern, so the site calendar end time is used (S16).

## Design

- Entries of kind `responsible` (S5; shared with SAF-41): one current row per role (`responsible`, `coordinator`) with `user_id`, `basis` (`named`, `handover`, `named_by_supervisor`), `status` (`current` or `transferred`; forward move only). Naming warns when the person lacks the authorized scoped qualification for the pinned revision (S9; warning only, D6).
- Handover entries of kind `handover_ack`: side `offgoing` (must be the current responsible; caller = that person) and side `oncoming` (caller = the named incoming user), each recorded by its own actor. When both exist for one handover, in the same transaction the previous `responsible` row moves to `transferred` and a new row (basis `handover`) is current. Same person on both sides: 409 `handover_same_person`. If the off-going person has left, a holder of `pack_records.approve` names a new responsible with a reason (basis `named_by_supervisor`), which is recorded and never blocks.
- Endpoints (area `pack_records`, verb edit): `POST /lockout-records/{id}/responsible`, `POST /lockout-records/{id}/handover` (body: `side`, `toUserId` for offgoing).
- Shift end sweep `LockoutShiftJobs.RunInScopeAsync(scopes, org, ct)` (Retention module, one line in `OrganizationJobs.cs`, every cycle, idempotent). For each site with open lockout records it reads the site calendar's shift end for the local date (site time zone). When `now >= shiftEnd` and the record was opened before `shiftEnd` and has no `current` responsible entry, it sends `INotifier` type `lockout_no_responsible` (manifest, S26) to the site's supervisors and Safety Coordinator holders with `DedupeKey` `lockout_no_responsible:{recordId}:{shiftEndUtc:yyyyMMddHHmm}` and writes `records.lockoutrecord.shift_end_alerted`. The sweep never changes a record (S27: system actor only notifies). A site with no shift end in its calendar produces no alert and the lockout screen shows "Shift end is not set for this site; no shift-end alert is sent" (nothing is invented).
- Audit: `records.lockoutentry.responsible_named`, `records.lockoutentry.handover_acknowledged`, `records.lockoutrecord.shift_end_alerted`.
- Thin screen: responsible and handover panel on the lockout detail (name, acknowledge as off-going or on-coming).
- RS: audit, isolation (sweep runs per organization under RLS), roles (approve verb for the supervisor path), identity (each acknowledgment under its own user).

## SME lens notes

- Walter Fontaine [SME]: the rule is orderly transfer; an alert at shift end with no named person is the minimum a safety person will accept.
- Priya Nair [SME]: do not guess the shift; if the site calendar has no shift end say so on screen rather than alerting at a made-up time.

## Acceptance

### SAF-42-AC1: shift end alert with no responsible person

- **Given** Plant 1 (America/Chicago) with a day shift ending 14:30 local on 2027-03-08 (CST, 20:30Z), open lockout LR-0007 opened 07:10 with no `responsible` entry, and Carla Mendes (Supervisor) and Dev Patel (Safety Coordinator)
- **When** the sweep runs at 20:35Z, then again at 20:50Z
- **Then** Carla and Dev each receive one `lockout_no_responsible` notice with key `lockout_no_responsible:LR-0007:202703082030`, the second run sends nothing new, and `records.lockoutrecord.shift_end_alerted` is written once

### SAF-42-AC2: orderly handover with two acknowledgments

- **Given** Ana Ruiz is `current` responsible on LR-0007 and Dan Ortiz comes on at 14:30
- **When** Ana records the off-going acknowledgment naming Dan at 14:20 local and Dan records the on-coming acknowledgment at 14:28
- **Then** Ana's row is `transferred`, Dan's row is `current` with basis `handover`, both acknowledgments name their own user and time, and no alert is sent at 14:30

### SAF-42-AC3: wrong person or same person is refused (negative)

- **Given** a pending off-going acknowledgment naming Dan
- **When** Cole Ames tries the on-coming acknowledgment, and Ana names herself as the incoming person
- **Then** the first is 403 `not_the_incoming_employee` ("Only Dan Ortiz can accept this handover."); the second 409 `handover_same_person`; the responsible row is unchanged

### SAF-42-AC4: unauthorized named person is warned, not refused (D6)

- **Given** Dan has no authorized scoped qualification for LOTO-PRESS-04 revision 3
- **When** Dan accepts the handover
- **Then** the handover completes with warning `not_authorized_for_procedure` stored on the entry and Carla notified; nothing is blocked

### SAF-42-AC5: tenant and site isolation with negative control

- **Given** LR-0007 at Plant 1, a Bravo administrator and an Alpha user at Plant 2
- **When** each calls the responsible and handover routes, and the sweep runs for Bravo
- **Then** both users get 404 with the same body as an unknown id; the Bravo sweep sends no notice about Alpha records; negative control NC1: Carla reads the record (200), NC2: Ana names a responsible (201)

### SAF-42-AC6: site without a shift end

- **Given** Plant 3 with no shift end in its calendar and an open lockout with no responsible person
- **When** the sweep runs
- **Then** no notice is sent, no audit row is written, and the lockout screen shows the "Shift end is not set" message

### SAF-42-AC7: audit in the same transaction

- **Given** an on-coming acknowledgment and a forced audit failure
- **When** the request runs
- **Then** no entry is stored and the previous responsible row stays `current`; in the passing case `records.lockoutentry.handover_acknowledged` exists with the transfer

## Deferred

- WOM-53 (the core shift handover log) and G10 stay open in core; this row builds the pack's own entries only. Shift definition beyond the site calendar (per-person availability) is not used. Owner: a later run that builds WOM-53.

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Person lists on the record (responsible, handover, notices) come from the record-scoped people read, id and name only (F868, RS identity) - no users.view grant to the Authorized Employee template.
