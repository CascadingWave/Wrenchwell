---
id: PEN-34
title: "Permit engine"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R5"
status: Resolved
source: "K file row PEN-34; CG-28; F1 G1; SAF-01, 24, 47, 48, 50; grounding K5 PEN-34 (SAF-34a, 34b, 34c); K3 (signer slots, record signatures); K1 (PEN-03 minimum-wait clock)"
tag: PARTIAL
decisions: ["Addendum D15", "D4", "D7", "D11", "D12 (not used here)", "D20", "D26", "D28", "D30", "D5 (version stays with the permit)", "PD4", "D4a"]
owner-overlap: "WOM-27 (start gate, Closed, Run 3), PEN-03 (minimum wait, R1), PEN-20/22/24/26 (slots, step-up, separation, R3), PEN-35 (pinned procedure revision), PEN-37 (a permit may place a hold), PEN-53 (offline cache client, R7), PMS-22 (reminder_log), PEN-15/16 (retention floor and anchors, R2)"
screens: ["Permit template list and detail (existing Checklists admin pattern, adds a Versions tab)", "Permit panel on the work order and a Permits tab on asset and location detail (existing panel pattern)"]
components: []
---

# PEN-34 - Permit engine

## Requirement

Full source text: "**Permit engine.** A permit template (D4a, PD4, WOM-27) defines: fields, required signer roles, authorized duration (minimum and maximum, PEN-03), cancel step, status, links to work orders and to other permits, expiry reminders (PMS-22), a **hard-stop flag** (protected attribute, AI never sets it), a cached status with staleness limit for offline use (PD4), and a retention setting. Issued permits keep their template version. **Acceptance:** a permit expires on time, reminders fire, and a work order start is blocked when a hard-stop permit is missing or expired"

## Grounding

Tag: PARTIAL (K5). REUSE: `app.permit_template` with `legally_required` (the D4a hard-stop flag) and `validity_hours`; `app.work_order_permit` with `expires_at`, status current/expired/cancelled and the terminal trigger; the start gate that fails closed; the `PermitExpiryJobs` sweep; the template and permit endpoints and audit events. NET-NEW: template fields, signer slots, versions, a minimum and a maximum duration, a defined cancel step, permit links, lead-time reminders, a permit that attaches to something other than a work order, the cached-status contract.

Evidence (from K5):
- `app.permit_template` M037_Checklists.sql:180-202 (`legally_required`, `validity_hours` 1..8784, `active`, `pack_id`); header M037:29 "definition only".
- `app.work_order_permit` M038_SignaturesSafety.sql:163-201: `work_order_id uuid NOT NULL`, `ck_work_order_permit_validity`, status check, `tg_work_order_permit_terminal`.
- Gate: `StartGateContracts.cs:6` (`GatePermit`), `StartGate.Evaluate` (~:45, hard item has no override), `UnavailableMessage` line 41; `WorkOrderSafetyPanel.cs:131` `IsCurrent(p, now)`.
- Expiry job: `Wrenchwell.Hosting/PermitExpiryJobs.cs:13`, `Kind = "work_order_permit_expiry"`, registered `WorkRegistration.cs:80-81`.
- Reminder claim table and the CHECK to widen: `reminder_log_item_type_check` (M066_InventoryWidenings.sql:26-29), C# list `Run4PmGeneration.cs:126`.
- No permit signer value in `app.signature.subject_type` (M038:43), so permit signing uses the R3 record signature path (K3 PEN-25 `app.record_signature`).

SAF findings for this row:
- SAF-34a: K lists PEN-34 dependency "none" but the acceptance leans on WOM-27 (Closed) and PEN-03 (Should, R1). PEN-03 is a hard prerequisite; R1 is built before R5, so the dependency is honoured by round order.
- SAF-34b: "a permit expires on time" is already true. The gate also checks `expires_at` at read time, so an unswept permit still blocks. That rule is kept and tested.
- SAF-34c: WOM-27's entry says presence and currency only are checked there (`docs/requirements/entries/WOM-27.md:13`), so PEN-34 extends and never replaces.
- K3 note: the signer slot tables are owned by R3 (PEN-20, PEN-24). Names used here follow the Addendum (D7, D11); if R3's build names differ, the R3 names win and this entry is read through them.

## Design

Template (D15, additive; no applied migration is edited; new migration, number assigned at build):
- New `app.permit_template_version` (composite PK org_id,id; UUIDv7; FORCE RLS; no DELETE grant; recipe of `tg_checklist_version_frozen`): `permit_template_id`, `version_no`, `state` draft|published|retired, `fields_schema jsonb` (list of key, label, type text|number|date|choice, required), `signer_slots jsonb` (slot_no, meaning code, signer role, required; ordered), `max_duration_minutes`, `min_wait_minutes` and `early_close` block|reason (the PEN-03 minimum-wait template fields, enforced by the shared minimum-wait gate from R1), `cancel_requires_signature boolean`, `hard_stop boolean` (copied from the template at publish, frozen), `reminder_lead_minutes integer[]`, `retention_months integer NULL` (applies PEN-15 floor; a lower value follows the PEN-15 acknowledgment rule, R2), `published_at/by`. Unique `(org_id, permit_template_id, version_no)`. A trigger freezes every content column once state is published; only published to retired may change.
- `app.permit_template.legally_required` stays the single hard-stop flag. It is a protected attribute (RS): only a person actor with the template administer permission may change it; an AI, automation rule, import or service actor is refused by a service guard (`ProtectedAttributeGuard`) and a structural test asserts the AI and Automation modules have no reference path to the setter. A change writes `checklists.permittemplate.hard_stop_changed` with old and new value.
- Editing fields, slots, durations or reminders on a template that has a published version creates a new draft version; the existing PUT keeps changing name and active only. Legacy templates (no version) keep working: their permits have a null version id.

Permit instance (additive on `app.work_order_permit`):
- `permit_template_version_id` nullable (null = legacy), `field_values jsonb` (validated against the version schema, canonical JSON for signing), `subject_kind` and `subject_id` nullable, and `work_order_id` relaxed to nullable. A CHECK `ck_work_order_permit_one_subject` says exactly one subject form: work order id set with kind and id null, or work order id null with `subject_kind IN ('asset','location_node')` and subject id set. This relaxes the NOT NULL and is disclosed (D15, same pattern as D4). No backfill update is made (the terminal trigger would refuse it).
- Status list widened additively with `pending` (all required signer slots not yet signed). A pending permit never satisfies the gate. Activation (last required slot signed) sets `issued_at` and `expires_at = issued_at + duration` once, in one transaction; `expires_at` never exceeds `issued_at + max_duration_minutes` (absolute instants, DST safe).
- Signing: each slot is signed through the R3 record signature path (`app.record_signature`, record type `work_order_permit`), using R3's pre-sign step (slot order, separation of duties D11, step-up). Cancel with `cancel_requires_signature` needs the cancel slot signed before status becomes cancelled.
- Minimum wait: when a version has `min_wait_minutes`, activation starts a clock with `subject_kind = permit` (R1 relaxed clock subject, `ClockEventStarter`, idempotent on the permit id); cancel or close before it ends is refused (`early_close = block`) or needs a reason (`reason`), through the same gate function as PEN-03.
- Links: new `app.permit_link` (org_id, id, permit_id, target_kind work_order|permit, target_id, link_kind, created_at/by, ended_at/by; no DELETE; ended not deleted). The start gate reads permits for a work order through `work_order_id` or an open `permit_link`.
- Reminders: widen `reminder_log_item_type_check` with `work_order_permit` (drop and re-add NOT VALID then VALIDATE; also `Run4PmGeneration.cs:126`); a new `PermitReminderJobs` beside `PermitExpiryJobs` claims each lead time with `INSERT ... ON CONFLICT ON CONSTRAINT uq_reminder_log_dedupe DO NOTHING` before notifying (existing notification template pattern; new template `work_order_permit_expiring`). The widening is shared with other rounds (R6 timed entry and valid-through): each migration restates the full list valid at its build order.
- Cached status contract (PD4): `GET /permits/status` returns, per permit, `status`, `expires_at`, `hard_stop`, `as_of` and `verified_until = as_of + staleness`. The limit is an administrator rule `permit_status_staleness_minutes` in rule set `platform.offline_status` (admin set; default 60 minutes, reversible). A client past `verified_until` shows "status unverified"; for a hard-stop permit the start gate fails closed. The mobile cache half is deferred (D26, Run 8).
- Retention: record type `work_order_permit` stays (regulated); a permit with no work order follows its own anchor (the stamper treats a null follows column as own anchor, event closed at expiry or cancel: build fork K500 range if the stamper cannot). New record type `permit_template_version` (event retired, purge false). `permit_link` is a join row of a registered parent (exemption row in `docs/audit/table-registration.md`).
- Endpoints (permissions reuse the existing permit routes: `Areas.Checklists, Actions.Administer` for template and version routes; the same permission as `POST /work-orders/{id}/permits` for permit routes, read from SignatureEndpoints.cs:50-56 at build; no new verb): `POST /permit-templates/{id}/versions`, `PUT /permit-template-versions/{id}`, `POST .../{id}/publish`, `POST .../{id}/retire`, `POST /permits` (non-work-order subject), `POST /permits/{id}/slots/{n}/sign`, `POST /permits/{id}/links`, `POST /permits/{id}/links/{linkId}/end`, `GET /permits/status`.
- Audit (same transaction, three segments): `checklists.permittemplateversion.drafted`, `.published`, `.retired`, `checklists.permittemplate.hard_stop_changed`, `workorders.permit.updated`, `workorders.permit.slot_signed`, `workorders.permit.activated`, `workorders.permit.linked`, `workorders.permit.link_ended`, `workorders.permit.cancelled_early`, `workorders.permit.reminder_sent`; existing `workorders.permit.added/cancelled/expired` keep their names.
- Thin screens: Versions tab on the permit template detail (existing Checklists admin pattern), permit panel gets slots and links, Permits tab on asset and location detail. No novel design (D27).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a hot work permit that is not signed by every named role must not count as issued, and the hard-stop flag must not be settable by anything but a named person [INF].
- Priya Nair [SME]: freezing the version at issue is the same recipe as checklist versions; reuse it rather than a second mechanism [INF].

## Acceptance

### PEN-34-AC1: a permit expires on time (DST-safe)
- **Given** a published version "Hot work v2" with max duration 480 minutes and a permit activated 2027-03-13 22:00 America/Chicago (04:00Z on 2027-03-14) on work order WO-0412
- **When** the clock reaches 12:00Z on 2027-03-14 (07:00 CDT, eight real hours later)
- **Then** the permit is expired at that instant, `expired_at` is stamped once by the sweep, the gate already refused it at read time before the sweep ran, and `workorders.permit.expired` is written once

### PEN-34-AC2: start blocked when a hard-stop permit is missing, pending or expired (negative)
- **Given** a template with hard stop true and work order WO-0412 with no current permit, then a pending permit, then an expired permit
- **When** a technician starts WO-0412 in each case
- **Then** each start is refused with no override and names the permit, and with the status service unavailable the answer is "Cannot confirm the permit, try again" (fail closed); a current permit lets the start through

### PEN-34-AC3: issued permit keeps its template version
- **Given** permit P-77 issued under version 2 and version 3 published on 2026-12-09 with a shorter maximum duration
- **When** P-77 is read and a new permit P-78 is issued
- **Then** P-77 still shows version 2 fields and slots, P-78 shows version 3, and an edit of a published version is refused with `permit_template_version_frozen`

### PEN-34-AC4: reminders fire once per lead time (idempotency)
- **Given** a version with `reminder_lead_minutes` [240, 60] and a permit expiring 2026-12-10 18:00 America/Chicago
- **When** the reminder job runs at 14:00, again at 14:01 and a second worker runs at the same moment
- **Then** exactly one `work_order_permit_expiring` notice and one `workorders.permit.reminder_sent` row exist for the 240 lead time, one more appears at 17:00 for the 60 lead time, and no claim is duplicated

### PEN-34-AC5: slots, order and concurrency
- **Given** a version with slots 1 issuer and 2 safety supervisor, and two supervisors signing slot 2 at the same moment
- **When** slot 2 is signed before slot 1, then slot 1, then both supervisors submit slot 2
- **Then** the early attempt is refused naming slot 1 (`permit_slot_order`), one supervisor succeeds, the other gets 409 `permit_slot_already_signed`, the permit activates once, and each success wrote `workorders.permit.slot_signed` and the R3 signature row in the same transaction

### PEN-34-AC6: permit on a non-work-order subject and minimum wait
- **Given** a permit created on asset PUMP-12 (subject kind asset) with `min_wait_minutes` 60 and `early_close` block, activated 2026-12-10 09:00 America/Chicago
- **When** cancel is attempted at 09:30 and again at 10:05
- **Then** the first is refused `permit_minimum_wait_not_reached` with the earliest time 10:00, the second cancels, and with `early_close` reason the 09:30 attempt needs a reason and writes `workorders.permit.cancelled_early`

### PEN-34-AC7: protected hard-stop flag (negative, RS)
- **Given** an automation rule, an import job and an AI actor
- **When** each tries to set `legally_required` true or false
- **Then** each is refused and nothing changes, while an administrator person succeeds and `checklists.permittemplate.hard_stop_changed` records old and new value

### PEN-34-AC8: tenant isolation with negative control
- **Given** permit P-77 and template version ids of organization A, and an out-of-site user of organization A for a permit at another site
- **When** an organization B administrator and the out-of-site user request those ids and `GET /permits/status`
- **Then** both get 404 and see no row; the negative control NC1 (owner context sees A's rows) and NC2 (owner write not refused by policy) pass in `INT/Run9`

### PEN-34-AC9: cached status staleness contract
- **Given** the limit set to 30 minutes and a status read at `as_of` 2026-12-10 09:00 America/Chicago
- **When** the client checks at 09:31
- **Then** the contract gives `verified_until` 09:30, the client shows "status unverified", and a hard-stop permit is treated as not confirmed

## Deferred

The device cache and its "status unverified" display (client half) wait for Run 8 (D26); the server contract is built here.

## Resolution (Run 9 R5)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests b045fa0 (QA, before the code) and the QA fix 3b5867e; code a40422a (checkpoint), bb28c22 (M099 and the R5 backend), 40fe4c2 (screens), a34b9c5 (disclosed amendments K690, K691).
- Suites: unit 2211/2211; structural Run9RoundR5 91/101 red -> 101/101, regression slices 227/228 then 118/118 after the openapi regeneration; integration R5 119/119 red -> 119/119 (isolation 60/60 after the QA fix), Permit|StartGate|Checklist 215/216 (the same test), Document|Asset 269/269, Location|Timeline 86/86, Reminder|Notification 50/50, Report|Kpi|Compliance 155/155, Isolation 1465/1466 then K690 (23/23), Run9.R3|R4|R4Fix|R5 341/341; frontend R5 specs 20 red -> 20/20, full 1999/1999; ng build initial 599.00 kB of 600 kB; E2E run9-r5 first pass 3/3, then 3/3 twice, route sweep 2/2 (staff 104/112, operator 10/11, 0 errors), run9-r1..r4 + assets-r4 + locations-r4 18/18; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Permits, holds, documents and the mothballed status are RS for Scott (Gate 5: K532-K545, K667-K691). Several screens are API-only in R5 (finding R9-F19). The orchestrator closes after merge.
- This entry: permit detail, slot signing, cancel, links and the status screen are API-only in R5 (R9-F19); the device half of AC9 is with Run 8 (D26).
