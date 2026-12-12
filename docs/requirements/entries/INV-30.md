---
id: INV-30
title: "Measuring instruments and calibration records"
module: "Parts, inventory and purchasing (INV) - Calibration"
priority: Should
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-30; Runs/Run5/work/grounding_B.md section 1 INV-30, A18, AM-18; grounding_A.md section 1.3; Addendum Run 5 D20"
parent: "INV-30 (Module D). Round R4."
decisions: ["Addendum D20", "Addendum D24", "Addendum D25", "RS8", "A18 (grounding_B)"]
owner-overlap: "AST-30 (custody and instrument class, Later; no check-out block here), PMS-01 and PMS-03 (regulated PM from Run 4), PMS-22 (due date and reminders), WOM generation via IWorkOrderGenerator, FDA-24 to FDA-33 (Food pack, 1.1, not built)"
screens: ["scr-cal-record", "scr-cal-list"]
components: ["CalibrationService", "CalibrationStateTable", "asset.measuring_instrument flag", "OutOfToleranceFollowUp (IWorkOrderGenerator)"]
---

# INV-30 - Measuring instruments and calibration

## Requirement

Full source text (Module D, controlling): "**Measuring instruments** are assets (AST-30, instrument class); calibration is a regulated PM (PMS-01, PMS-03) with calibration records and actual values (FDA-07, a pack hook, Module F not drafted); the due date uses the expiry service owned by PMS-22 (PR03 2.4, 2.5)."

Audit first (A18): Run 1 and Run 4 already built assets, regulated PMs with a hard maximum interval and actual values on the PM record. This entry builds only the gap: a calibration record with as-found and as-left values and an out-of-tolerance follow-up. The Food pack rows FDA-24 to FDA-33 are not built (AM-18); no custody check-out block (AST-30 is Later).

Screens: scr-cal-record (calibration record form, also shown as a tab on the asset detail for instruments), scr-cal-list (due and overdue instruments). Permission area: inventory (view, create, edit, administer). The inventory area has no approve verb, so approval of a record is held by `inventory.edit` of a person other than the performer (amendment A2, duty separation, audited, RS; the Supervisor baseline holds it). The sealed record is read-only.

REUSE (confirmed paths): asset service and classes (`backend/src/Wrenchwell.Modules.Assets`); regulated PM fields and PMS-22 due-date and reminder service (`backend/src/Wrenchwell.Hosting/ReminderJobs.cs`); `IWorkOrderGenerator` in Work.Contracts (Run 4 D2) for the follow-up order; `IFileService` for the certificate file; sealed-record idiom `tg_work_order_child_sealed` (M039:252) as the pattern for the sealed record trigger. NET-NEW: `calibration_record` (M064), the asset flag `measuring_instrument` (M060), the state table, scr-cal-*, the impact list report. Grounded by search: calibration (only inspection and readings exist; no calibration table).

State table, calibration record (Draft > Approved, sealed): Draft to Approved (approver is not the performer; the record is then sealed and cannot be edited or deleted). Fields: asset, performed on, performed by, standard or reference used (text with certificate number), as-found value and as-left value with tolerance low and high, result pass | fail | adjusted, certificate file, next due. Events: `inventory.calibration.recorded`, `inventory.calibration.approved`.

Decisions (Addendum D20): an out-of-tolerance as-found value creates a follow-up work order through `IWorkOrderGenerator` and a recorded impact list (work orders closed since the last good calibration, as a read-only report, never rewriting them); records are retained and never purged (RS8); results are record-keeping aids, not certification; no custody check-out block.

Amendment AM-18 (Run 9): the citation 'FDA-07, a pack hook, Module F not drafted' is replaced by 'FDA-24 to FDA-33 (Food pack)'. The quotation above is kept as the source text; status unchanged (Closed); no code change.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: as-found and as-left are the two numbers an auditor asks for; the reference standard and certificate must travel with them [V grounding_B INV-30].
- Anil Raman [SME]: an out-of-tolerance finding needs an impact review of work done since the last good calibration [V grounding_B INV-30 failure modes].
- Walter Fontaine [SME]: nothing here is certification; the record is the customer's evidence, retained and sealed [INF].
- An instrument past due is still visible and flagged; blocking use is custody (AST-30, Later) [V].
- Roles, audit, retention: RS. Calibration records are sealed and never purged (D25).

## Acceptance

### INV-30-AC1: Mark an asset as a measuring instrument

- **Given** an asset and a user with assets.edit
- **When** the user sets the measuring instrument flag
- **Then** the asset shows a Calibration tab and appears in scr-cal-list, the change is audited, and no custody table is created

### INV-30-AC2: Record a calibration with as-found and as-left

- **Given** an instrument with tolerance 10.00 plus or minus 0.05
- **When** a technician records performed on, standard used, as-found 10.08, as-left 10.01, result adjusted, a certificate file and next due
- **Then** the record is Draft with all values stored in exact decimals, `inventory.calibration.recorded` is audited, and the certificate is attached through the file service

### INV-30-AC3: Approval seals the record

- **Given** a Draft record and an approver other than the performer
- **When** the approver approves it
- **Then** the record is sealed with `inventory.calibration.approved`, any later update or delete is refused (database trigger and service), and a correction is a new record

### INV-30-AC4: Performer cannot approve (negative)

- **Given** a performer who also holds the approval permission
- **When** they approve their own record
- **Then** the approval is refused with a stable code and the record stays Draft

### INV-30-AC5: Out-of-tolerance creates a follow-up work order and an impact list

- **Given** an as-found value outside the tolerance and three work orders closed on the asset's linked processes since the last passing calibration
- **When** the record is approved
- **Then** a follow-up work order is generated through `IWorkOrderGenerator` with source linked to the record, the impact list shows the three orders read-only with their closed dates, the closed orders are not altered, and the follow-up does not duplicate when approval is retried

### INV-30-AC6: Due date and reminder through PMS-22

- **Given** a next due date 30 days away
- **When** the reminder sweep runs twice
- **Then** one reminder per recipient per threshold is created by the existing PMS-22 service, scr-cal-list shows due and overdue states, and no second reminder scheduler exists

### INV-30-AC7: Regulated PM actual values stay as built

- **Given** a regulated calibration PM with recorded actual values from Run 4
- **When** a calibration record is approved for the same instrument
- **Then** the PM data is untouched, the two are linked by asset, and no PM change control is triggered

### INV-30-AC8: Isolation, site and permission (negative)

- **Given** a user of organization B, a user without inventory.view, and an instrument at Site B read by a Site A user
- **When** each requests the record
- **Then** B and the Site A user get 404 with the missing-record body, the user without the verb gets 403, and nothing is stored

### INV-30-AC9: Idempotent record and approve

- **Given** a record create and an approve sent twice with the same X-Client-Operation-Id
- **When** the second request arrives
- **Then** one record, one approval and one follow-up order exist

## Out of scope here

Custody check-out and the block of out-of-calibration instruments (AST-30, Later); FDA-24 to FDA-33 and Food pack content (1.1); calibration labs or vendor email; uncertainty budgets; AI deciding a result.

## Open questions

- Which permission verb approves a calibration record (lean: `inventory.edit` held by a different person than the performer, because the inventory area has no approve verb; the Developer records the fork; orchestrator default, to confirm).
- Whether an impact list should also cover work orders on assets measured by the instrument (lean: by the asset's own closed orders only in 1.0).

## Test notes

unit: tolerance evaluation with exact decimals (as-found, as-left). structural: sealed trigger present, no DELETE grant, events registered, migration lock entry, no custody reference. integration: seal and refusal paths, performer-approver rule, follow-up order once, impact list read-only, reminder dedupe, 404 cases, idempotent retry, isolation class with negative control. e2e (desktop): flag an asset, record, approve, see the follow-up order. frontend unit: record form and tab.

## Closure

Resolved in Run 5 R4: gap audit first (checklist readings store min/max and out-of-tolerance only; no as-found/as-left, standard, next due, certificate or non-performer approval existed), then calibration records (CAL-) on assets flagged as measuring instruments: points with as found, as left and tolerances, server-computed result, approval and seal by a person who is neither performer nor recorder (inventory.edit), sealed by trigger and never purged, out of tolerance creates one corrective follow-up order through the inspection order port (source calibration, priority urgent, K229, K242) with the impact list; due status and reminders through the PMS-22 job (calibration_record source); list with Export CSV. Not built: a performer picker (the recorder is the performer, or a provider is named) and certificate upload from the record screen (the column and attachment type exist).

Evidence: Run 5 round R4 on branch feature/20261107-wrenchwell-run5 (R4 commit; red against fbbc1eb, green R4 integration 85/85 and structural 57/57, E2E run5-r1..r4 on the Developer stack, full backend regression). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
