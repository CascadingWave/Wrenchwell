---
id: SAF-37
title: "Lockout record on a work order"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-37 (Should, Pack-2; REG 1910.147(c)(5)(ii)(D), (c)(8), (c)(9), (d)(4)(i); OSHA directive paragraph 8.d; SME:WF L5); no CG id; grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S8", "S15", "S22", "S23", "S27", "S28", "SFD2", "SFD5", "D4", "D6"]
owner-overlap: "SAF-35 (authorized-employee warning, R1), SAF-34 (authorized list), SAF-13/S5 (pack_record_link, pack_record_entry, R1), SAF-20 (pinning), SAF-68 (retention), WOM-26 (safety panel), WOM-27, PEN-13, PEN-27"
screens: ["Lockout record detail (records/lockout/:id)", "Lockout record list (records/lockout)"]
components: []
---

# SAF-37 - Lockout record on a work order

## Requirement

Full source text (verbatim, F1 file row SAF-37):

> **Lockout record on a work order.** A work order can carry a lockout record: procedure and revision pinned; for each isolation point used, the device identifier, whether lock or tag, **who applied it and when**; affected employees notified before application (who and how, recorded by the authorized employee). The record is linked to the work order, the asset and the procedure. An authorized-employee check applies as in SAF-35. Each person's own devices are recorded under that person only; the record cannot be created on behalf of another person's device.

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: PARTIAL (G5.md). REUSE: the pack record shell, statuses, addenda and sealed-when-closed trigger; per-person identity of the signer; document pin and the core `loto` safety item; qualification gate. NET-NEW: the pack record to work order link, per-isolation-point rows with their own actor, the pinned procedure revision on the record, "affected employees notified before application".

- `app.pack_record` has `asset_id`, no `work_order_id` (`Wrenchwell.Data/Migrations/Sql/M089_PackRecords.sql:36-55`); field kinds are scalar only (`Wrenchwell.Data/Setup/SystemSeeder.Packs.cs:12`; `Wrenchwell.Modules.Retention/PackRecordSupport.cs:211-244`). Ruling S5 adds `pack_record_link` and `pack_record_entry` (built in R1).
- `SignRecordSlot` has no signer parameter, so the caller is always the signer (`Wrenchwell.Modules.Retention.Contracts/SigningContracts.cs:125`); the same rule is applied to entries (no `onBehalfOf`).
- `app.document_pin` and the core safety item kind `loto` (`M099:304-345`; `M037:295,578-598`; `WorkOrderSafetyPanel.cs:301-307`); a pack record has no pin.
- Work order children are sealed on Closed by `tg_work_order_child_sealed` (M038, `M099:344`); the entry table must NOT use that trigger (SAF-39 and SAF-44 need writes after close).
- A signature signs a record version and every edit bumps it (`RecordSigning.cs:213`, `PackRecordService.cs:134`), so mutable per-device data lives in entries, never in `fields` (finding 6).
- Not found by `isolation point`, `device_id` (lock), `energy` in any record table; the only lockout code is the checklist safety item (`Checklists.cs:131,141,480`).

SAF findings for this row: (1) F1 "linked to the work order, the asset and the procedure" assumes a link a pack record does not have; (2) "each isolation point used ... who applied it and when" is a repeating list while pack fields are scalar; (3) "authorized-employee check applies as in SAF-35": the data (`procedure_authorization`) exists but no work-order start check reads it (grep `ProcedureAuthorization` finds only Retention and Identity code), so SAF-35 (R1) is a separate build that this row calls. Also finding 5: a pack record cannot be carried by the mobile sync (`MobileSyncFeed.cs:31-46`), so offline capture is not built (see Deferred).

## Design

- Record type `lockout_record` (manifest key `record_types`, S1; energy control family row, S3): `regulated` true, signature level simple, statuses `open` and `closed` (closing), retention default from SAF-68 (R6; "none stated" in the source, default keep). `fields` (scalar, set at create, not changed during the job): `group_mode` bool, `work_description` text (max 300), `no_procedure_reason` text (10 to 500, required only when no procedure revision is linked). Nothing that changes during the job is stored in `fields`.
- Links (`pack_record_link`, R1): `work_order` (exactly one), `asset` (taken from the work order, exactly one), `document_revision` (the procedure revision, at most one). Pinned revision: the work order's `document_pin` for kind `loto` when present (S8: pinned at safety panel acknowledgment); else the caller names `procedureRevisionId`; a draft is refused `revision_not_approved`, a superseded one `revision_superseded` (S8).
- Entries (`pack_record_entry`): this row uses `entry_kind = device` (see the spec section 2.2): `code` = device identifier, data `device_kind` lock or tag, `point_label`, `energy_type`, `status` applied, actor = the caller, `occurred_at` = server time. A DB trigger backstop keeps `actor_user_id = created_by` (R1). No `tg_work_order_child_sealed`.
- Service `LockoutRecordService` (Retention module, thin, calls the generic entry service). Create is one transaction: record, three links, audit. The SAF-35 warning check (R1) runs at the first device entry and logs a warning on the entry; it never blocks (S15, D6). "Affected employees notified" is a `notification` entry (SAF-38 step list); an application with no earlier `before` notification entry saves with warning `affected_not_notified_before_application`, never refused.
- Endpoints (area `pack_records`): `POST /lockout-records` (create; `.RequiresOperationId()`), `GET /lockout-records/{id}` (view), `POST /lockout-records/{id}/devices` (edit; apply a device), `GET /lockout-records/open` (view). Body of apply has no user field; a supplied `onBehalfOf` or `appliedBy` is 422 `entry_actor_is_caller`. Work order and site must be visible to the caller, else 404 (same body as unknown id).
- Audit (same transaction, module.entity.transition): `records.lockoutrecord.opened`, `records.lockoutentry.device_applied`, `records.lockoutentry.notified` (an affected-employee notice entry, who and how); existing `records.packrecord.created` also written. Event `records.lockoutrecord.opened` is the source row for the clock event code `lockout.record.opened` (added by R3, S11).
- Role grants (S22, manifest `role_templates`): template Authorized Employee grants `pack_records` view, create, edit, sign at the instantiated sites; Technician gets these only through that template granted to a person. Baseline roles unchanged.
- Protected attributes: none new; entries are person-only (S27: AI, rule or system actors are refused and audited). Retention record type: `lockout_record`; entries follow it.
- Thin screens (existing list and detail patterns, lazy route `records/lockout`): list of lockout records (site, work order, status), detail with an "Apply device" form on one screen (device id, lock or tag). The applicability notice (S4) shows on the detail screen.
- RS: isolation (RLS on link and entry, 404 across org and site), audit, retention (type registration), roles (template), identity (entry under the caller only).

## SME lens notes

AI lenses, not experts; no legal or compliance sign-off.

- Walter Fontaine [SME]: the rule says no employee affixes a personal device for another; the record must make that structurally impossible, not a convention.
- Rosalie Thibodeaux [SME]: a per-job form of many taps will not be used with gloves; applying a device must be one short screen and the record must never stop her working.

## Acceptance

### SAF-37-AC1: record with two devices under their own users

- **Given** organization Alpha, site Plant 1 (America/Chicago), work order WO-1042 on asset Stamping Press 4 (AST-0042) with pinned procedure LOTO-PRESS-04 revision 3 (effective 2027-02-01), and users Ana Ruiz and Ben Okafor with the Authorized Employee template at Plant 1
- **When** Ana creates the lockout record on 2027-03-08 at 07:10 local and applies lock device L-118 on point "Main disconnect", then Ben applies tag T-044 on point "Air supply valve"
- **Then** the record has links to WO-1042, AST-0042 and LOTO-PRESS-04 revision 3, shows two device rows with applier Ana Ruiz at 07:12 and Ben Okafor at 07:20 (stored UTC 13:12 and 13:20), and each row names its own user only

### SAF-37-AC2: not on behalf of another person (negative)

- **Given** the record of AC1 and Ben signed in
- **When** Ben sends apply with device L-119 and `appliedBy` set to Ana's user id
- **Then** the response is 422 `entry_actor_is_caller` with the message "A device is recorded under the person who applies it. Ask that person to record it." and no entry or audit row is written

### SAF-37-AC3: superseded or draft revision refused, never blocks the work (negative)

- **Given** LOTO-PRESS-04 revision 2 superseded on 2027-02-01 and a draft revision 4, and a work order with no pin
- **When** Ana creates a record naming revision 2, then revision 4
- **Then** the first is 422 `revision_superseded` ("Revision 2 of LOTO-PRESS-04 was superseded by revision 3. Use revision 3.") and the second 422 `revision_not_approved`; creating with `noProcedureReason` "No procedure on file for temporary conveyor" and no revision succeeds, and the work order status is unchanged in all three cases

### SAF-37-AC4: unauthorized applier is warned, not blocked (D6)

- **Given** Eli Haas (technician, Authorized Employee template, no authorized scoped qualification for LOTO-PRESS-04) and no `before` notification entry
- **When** Eli applies device L-120
- **Then** the entry is saved, the response carries warnings `not_authorized_for_procedure` and `affected_not_notified_before_application`, the supervisor Carla Mendes is notified by the SAF-35 path, and the warnings are stored on the entry

### SAF-37-AC5: tenant and site isolation with negative control

- **Given** the record of AC1, Bruno Silva (administrator of Bravo, no energy control family) and Pia Larsen (Alpha, sites Plant 2 only)
- **When** each calls `GET /lockout-records/{id}` and `POST /lockout-records/{id}/devices`
- **Then** both get 404 with the same body as an unknown id and see no row in `GET /lockout-records/open`; negative control NC1 reads as Carla (Plant 1, 200) and NC2 applies as Ana (201)

### SAF-37-AC6: audit in the same transaction, idempotent apply

- **Given** apply with `X-Client-Operation-Id` 0192f0aa-3700-7000-8000-000000000001, sent twice, and a second case where the audit writer fails
- **When** both calls run
- **Then** one entry and one `records.lockoutentry.device_applied` row exist and the second call returns the same entry (200); in the failing case no entry row exists

### SAF-37-AC7: the closed work order does not take a new record (negative)

- **Given** WO-0990 in status Closed on 2027-03-01
- **When** Ana creates a lockout record on it
- **Then** 409 `work_order_closed` ("This work order is closed. Open the lockout record on a new work order.") and no row is written

## Deferred

- Offline or dead-zone capture of a lockout record (the mobile sync carries no pack record, G5 finding 5; SAF-72 is deferred by S29): the record is web only this run and the screen says so. The native half belongs to the Run 8 mobile client (owed human check on a real device); the paper fallback is the control while offline.

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- Owed human check: the web device apply and remove forms on a real phone (S29; the native half is the Run 8 mobile client); the paper fallback is the control while offline.
