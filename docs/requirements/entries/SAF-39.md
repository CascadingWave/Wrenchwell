---
id: SAF-39
title: "Release record"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-39 (Should, Pack-2; REG 1910.147(e)(1), (e)(2), (e)(3), (c)(9)); no CG id; grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S22", "S27", "SFD5", "D4"]
owner-overlap: "SAF-37 (device entries), SAF-38 (step entries), SAF-40, SAF-41, SAF-44, PEN-27"
screens: ["Lockout record detail (release panel)"]
components: []
---

# SAF-39 - Release record

## Requirement

Full source text (verbatim, F1 file row SAF-39):

> **Release record.** Before devices are removed, the record shows: work area inspected, employees positioned, devices removed **by the person who applied them**, affected employees notified after removal. Removal is recorded per device with user and time.

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: PARTIAL. REUSE: per-person identity, the entry table, the close of a pack record. NET-NEW: per-device removal rows and the applier-only rule.

- A group slot gives one signature per person per slot (`RecordSigning.cs:222-232`, unique index `ux_record_slot_assignment_active`, `M095:182`); only roster members may sign (`RecordSigning.cs:231-232`). It gives one signature per person, not per device (SAF finding).
- Release facts are scalar `bool` fields in the F1 sense (`FieldKinds`, `SystemSeeder.Packs.cs:12`); but they change during the job, so they are entries, not `fields` (finding 6).
- Closing statuses and `closed_at` come from the type's status list (`M089:73-77`, `PackRecordService` close); a regulated record is sealed on close (`tg_pack_record_guard`, `M089:96-99`).
- Slot assignment is per slot, there is no roster copy (`M095:161`; not found by `copy roster`).

SAF findings: removal "per device with user and time" needs the per-device row of SAF-37; a group slot is not enough.

## Design

- Removal moves a `device` entry from `applied` to `removed` (the only status move the entry trigger allows besides `applied` to `removed_by_other` of SAF-40); columns written: `status`, `removed_at` (UTC, not before `applied_at`, not in the future), `removed_by` (= caller). Rule in service and DB trigger: `removed_by = applied_by` unless the SAF-40 exception entry exists in the same transaction (`removal_basis` = `applier` or `exception`).
- Release steps are `step` entries (as SAF-38): `area_inspected`, `employees_positioned` (expected before removal), `affected_notified_after` (a `notification` entry with phase `after`: who and how). Never blocking: a removal with the two "before" steps not yet recorded is accepted with warning `release_steps_incomplete`, because a physical lock that cannot be recorded makes the record false.
- Close guard (data on the type, `close_requires`, spec section 3): the record closes only when every device entry is `removed` or `removed_by_other`, and every release step is `done` or `skipped` with a reason, and `affected_notified_after` exists or is skipped with a reason. A refused close is 409 `close_requirements_open` listing each open item. Closing the lockout record never touches the work order (D4).
- Endpoints (area `pack_records`): `POST /lockout-records/{id}/devices/{entryId}/remove` (edit); close through the existing `POST /pack-records/{id}/status` (edit).
- Audit: `records.lockoutentry.device_removed` (data: device id, applied_by, removed_by, basis); existing `records.packrecord.closed` on close.
- Thin screen: release panel on the lockout detail: three release steps, devices table with a Remove button visible only on the user's own devices.
- Retention record type: entries follow `lockout_record`; a sealed record takes no entry (409 `record_sealed`), corrections by addendum only.
- RS: audit, retention (sealed on close), isolation, identity.

## SME lens notes

- Walter Fontaine [SME]: "removed by the person who applied" is the rule; the system should refuse the wrong person, not just log it.
- Priya Nair [SME]: the removal row must keep both names (applier and remover) so an auditor sees the exception path.

## Acceptance

### SAF-39-AC1: applier removes own device

- **Given** lockout record LR-0007 with device L-118 applied by Ana Ruiz at 2027-03-08 07:12 local, release steps `area_inspected` and `employees_positioned` done, and a `before`-phase notice
- **When** Ana removes L-118 at 11:50 local and records the `after` notification (Ben Okafor, in person)
- **Then** the device row shows status `removed`, `removed_by` Ana, `removed_at` 2027-03-08T17:50:00Z, basis `applier`, and the notification entry names Ben and the method

### SAF-39-AC2: another person is refused without the exception (negative)

- **Given** device T-044 applied by Ben Okafor, and Ana signed in
- **When** Ana sends the remove request for T-044
- **Then** 403 `removal_by_applier_only` ("Only the person who applied this device can record its removal.") and the row, entry and audit are unchanged

### SAF-39-AC3: close needs every removal, never touches the work order

- **Given** LR-0007 with T-044 still `applied` and WO-1042 in status Completed
- **When** Carla Mendes sets the record status to closed, then Ben removes T-044 and all release steps are done, and the record is closed again
- **Then** the first close is 409 `close_requirements_open` ("Device T-044 is still applied."), the second succeeds with `records.packrecord.closed`, and the work order status was Completed throughout

### SAF-39-AC4: release steps incomplete warn but do not refuse

- **Given** a record with no `area_inspected` row
- **When** Ana removes her device L-118
- **Then** the removal is saved with warning `release_steps_incomplete`, and the close stays refused until the step is done or skipped with a reason

### SAF-39-AC5: tenant and site isolation with negative control

- **Given** LR-0007 at Plant 1, Bruno Silva (Bravo administrator) and Pia Larsen (Alpha, Plant 2 only)
- **When** each calls the remove route with Ana's device id
- **Then** both get 404 (same body as an unknown id) and no row changes; negative control NC1: Carla (Plant 1) reads the device list (200); NC2: Ana removes her own device (200)

### SAF-39-AC6: concurrency and audit

- **Given** Ana sends the remove request twice at the same moment (same `X-Client-Operation-Id` 0192f0aa-3900-7000-8000-000000000001) and a second case with a different operation id
- **When** both run
- **Then** the first pair gives one `records.lockoutentry.device_removed` row and the same 200 result; the second case gives 409 `entry_already_removed` for the loser and exactly one audit row; a forced audit failure leaves the device `applied`

## Deferred

- None for this row. Roster copy for the group "removed" slot is done by the service in SAF-41.

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- The 409 close_requirements_open body names each open item in words (step names from the layout, R5-D4) and keeps the codes in a separate codes field.
