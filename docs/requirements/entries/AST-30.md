---
id: AST-30
title: "Check-in and check-out for portable assets and tools (custody)"
module: "Assets and Locations (AST)"
priority: Could
phase: run2
slice: R2
status: Closed
closed: "2026-11-02, merged in e3c5722 (Run 2, PR 5)"
source: "Business_Requirements/cmms-business-requirements-C-assets-and-locations.md"
parent: "AST-30 is a new requirement row, first built in Run 2. It owns the single custody mechanism; INV-29 refers to it."
decisions: ["D12", "DS3", "PR03 2.5"]
owner-overlap: "AST-30 owns custody; INV-29 refers to it (PR03 2.5); INV-30 refers here; PLT-53 badge PIN and PMS-22 expiry service are related and not built here"
screens: ["scr-ast-custody-list", "scr-ast-custody-checkout", "scr-ast-custody-checkin", "scr-ast-asset-detail"]
components: []
---

# AST-30 - Check-in and check-out for portable assets and tools (custody)

## Requirement

Verbatim from Module C of the business requirements (priority column: Could; source: CMP 1/4 (Limble Enterprise); competitive review CR-04; DEC DS3; PR02; PR03 2.4, 2.5; open question: none):

> **Check-in and check-out** for portable assets and tools, with who, when, expected return and condition. **Acceptance (added 2026-10-31, Panel Review 02):** the portable flag is set on the asset class; check-out and check-in by QR scan in no more than 2 taps, or badge QR plus PIN (PLT-53); an asset already checked out cannot be checked out again, enforced by a database constraint; overdue returns notify the holder and a supervisor; history is kept on the asset and in the audit trail; an asset out of calibration or out of service is blocked from check-out. **This row owns the single custody mechanism**; INV-29 refers to it (PR03 2.5). **Instruments are assets:** a measuring instrument (torque wrench, calibrated gauge) is an asset in an instrument class; its calibration is a regulated PM (PMS-01, PMS-03) and its certificate expiry uses the expiry service owned by PMS-22; INV-30 refers here

Built once for both AST-30 and INV-29 (decision D12). Implementation: table `app.custody_record` (holder, checked out by, out time, due-back, condition out and in, check-in time, status) from migration M026, flag `asset_class.is_portable`; tools are assets in a portable class (no tool table); partial unique indexes on open records; freeze trigger on closed records; state table per UI Standard section 11; overdue job on the OrganizationJobs pattern.

State table: `checked_out` -> `checked_in` (check-in); `checked_out` -> `overdue` (job, due-back passed); `overdue` -> `checked_in`. No other transitions. Audit events: `assets.custody.checked_out`, `assets.custody.checked_in`, `assets.custody.overdue_flagged`, `assets.custody.due_changed`.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Gwendolyn Hebert (storeroom) [SME]: a tool crib needs to see at a glance what is out, with whom and what is late; consumable parts are not custody items [V INV-29 text].
- Rosalie Thibodeaux (field) [SME]: two taps from a QR scan on a phone, or it will not be used [V AST-30 text].
- Anil Raman (assets) [SME]: custody is history on the asset, not an asset status; a checked-out asset is still the same asset in the same location tree [INF].
- Walter Fontaine (records) [SME]: the closed record is frozen; the condition at check-out and at check-in are recorded values, not edited later [INF].
- Terrence Boudreaux (fleet) [SME]: portable assets include vehicles' tools and test gear; vehicles themselves are out of scope [INF].
- Escalation: the BR says "a supervisor"; the data model has no reports-to field, so escalation goes to users holding the custody manage permission (D12) [V Addendum D12].

## Acceptance

### AST-30-AC1: Check out by scan in two taps

- **Given** an asset in a portable class and a user with permission to check out
- **When** they scan its QR, tap "Check out" and tap "Confirm" with holder, due-back date and condition (default: today plus the class default) filled
- **Then** one open custody record exists with holder, checked out by, out time, due-back and condition out, the asset detail custody panel shows it, and `assets.custody.checked_out` is audited

### AST-30-AC2: A second check-out is refused by the database (negative)

- **Given** an asset with an open custody record
- **When** a second check-out is attempted, including two requests at the same instant
- **Then** one succeeds at most; the other is refused with 409 and "Already checked out to <holder> since <time>", enforced by the partial unique index and not only by code

### AST-30-AC3: Check in with condition

- **Given** an open custody record
- **When** the holder or a custody manager checks the asset in with condition "damaged" and a note
- **Then** the record closes with check-in time and condition in, the asset shows available, `assets.custody.checked_in` is audited, and the closed record can no longer be edited (freeze trigger; no delete)

### AST-30-AC4: Overdue flagged and escalated

- **Given** an open record with due-back 2026-11-10 and the overdue job running daily
- **When** the job runs on 2026-11-11
- **Then** the record is flagged overdue once, the holder and the person who checked out are notified, users with the custody manage permission are notified (escalation), `assets.custody.overdue_flagged` is audited once, and a repeat run does not notify again; changing the due-back audits `assets.custody.due_changed` and clears the flag

### AST-30-AC5: Checked-out or out-of-service assets cannot be retired, transferred or checked out

- **Given** an asset that is checked out, and another that is out of service
- **When** a user retires or transfers the checked-out asset, or tries to check out the out-of-service one
- **Then** retire and transfer answer 409 "Check the asset in first", and check-out of the out-of-service asset is refused with the status named; nothing changes

### AST-30-AC6: Portable flag and tenancy

- **Given** an asset class without the portable flag, and a custody record of organization A
- **When** a check-out is attempted on an asset of that class, and a user of organization B requests the record or asset
- **Then** check-out is refused naming the class, B gets 404 with no write, and `app.custody_record` has org_id, FORCE row level security and an entry with a negative control in the isolation suite

## Out of scope here

Not in scope / deferred, with reasons from D12 [V Addendum D12]: badge QR plus PIN check-out (PLT-53, deferred); the "out of calibration" block of the BR text (deferred until the expiry service of PMS-22 exists; out-of-service block is built); lock or tag custody (lockout/tagout); consumables; supervisor chain (no reports-to field). Cross-site transfer of a checked-out asset is refused, not handled.

## Open questions

- Class default due-back period (days) and the permission names: Developer proposes and records; Scott may adjust.
- Whether the deferred out-of-calibration block should move to the PMS-22 run: lean yes [INF].

## Test notes

backend: state table, partial unique indexes, freeze trigger, overdue job idempotence. api: 409s, permissions, 404 across organizations. e2e: scan, check out, check in on the mobile viewport. Walked on a phone browser: not walked (owed human check).

## Closure (Run 2, Round E)

Resolved by the Developer at task complete (the Orchestrator closes after merge). Code: commit f42065a on feature/20261101-wrenchwell-run2. Tests were written first by the QA Engineer and shown red (60 integration, 3 structural, 25 frontend) before the change; the Database Engineer wrote M028 and its isolation class. Disposition: resolved, verified by automated tests and the Round E E2E on the Developer stack (headless, 320 px); a real phone browser is not walked (owed human check, as the entry says).

- Built once (D12): M028 `app.custody_record` (FORCE RLS, no DELETE grant, `ux_custody_open_asset`, freeze trigger `tg_custody_returned_freeze`), `asset_class.is_portable`, permission area `custody` (view, create, edit, administer) with the default grants of the spec 4.7 table, the baseline grants upgrade for existing organizations (F16, at Worker start), rule set `assets.custody`, list "Custody condition", four notification types; service `CustodyService`, guard `CustodyGuard`, job `CustodyOverdueJobs`, routes in `CustodyEndpoints.cs`; screens SCR-AST-019 to 021, the custody tab and Out banner on the asset, the Portable toggle on the class form, the Out marker and filter on the asset list.
- AC1: CustodyTests check-out defaults (holder me, condition good, due +24 h rounded up to the quarter hour), audit `assets.custody.checked_out` with its payload, the lookup by short code; E2E run2-roundE "AST-30 happy path": the scan landing `/assets/custody/check-out?code=` at 320 px checks out in one tap (two taps from the scan), the Out banner shows.
- AC2: two parallel check-outs give one 201 and one 409 `custody_already_out` (database index), a second check-out names the holder and time; isolation tests prove the index at the database.
- AC3: check-in with condition and note, record returned and frozen (database refuses any update; no delete for any role), `assets.custody.checked_in` with condition, duration, out_of_service_set and reason; damaged plus "Also take this item out of service" sets the asset out of service in the same unit of work with its own status event (E2E too); the administrator path needs a reason.
- AC4: CustodyJobTests with the injected clock: flagged once, audited once, holder and checker notified, escalation to custody.administer holders at the site only, one repeat after 72 hours, one holder reminder per day, no repeat on a re-run, a due date moved into the future clears the flag; a deactivated holder is skipped.
- AC5: retire, dispose, transfer request and completion of an out asset, a parent with an out child, and a class change to a non-portable class answer 409 `asset_checked_out` with nothing changed; check-out of an out-of-service, retired or disposed asset is refused naming the reason; the R3 guard tests stay green.
- AC6: a non-portable class is refused naming the class (422 `custody_not_portable`); another organization gets 404 on every route; `custody_record` is in StructureIsolationTests and CustodyRecordIsolationTests (14, with negative controls).
- Deferred with reason (D12): badge QR plus PIN (PLT-53), the out-of-calibration block (until PMS-22), lock or tag custody, consumables, supervisor chain. Decisions R2-28 to R2-38 and R2-41.
