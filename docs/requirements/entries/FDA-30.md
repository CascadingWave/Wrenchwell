---
id: FDA-30
title: "Reference standards traceability: expired standard warns and needs a reason"
module: "Pack D Food (FDA)"
priority: Should
phase: run16
slice: "F2"
round: "R6"
status: Deferred
source: "F2 file row FDA-30 (REG 117.40(f), 117.165(a)(1); SME:AR); Run 15 entry FDA-30 (status Open, not built); grounding Run 16 G4; Addendum PD26, PD30; Run 16 scope section 1 L"
tag: PARTIAL
decisions: ["PD1", "PD10", "PD26", "PD30", "RS-R6-2"]
owner-overlap: "FDA-26 (calibration record extension, built: standard_asset_id and standard_cert_expiry), FDA-24, FDA-28, FDA-52 (instrument packet), FDA-56 (person-only guards)"
screens: ["inventory/calibration/new", "inventory/calibration/:id"]
components: ["CalibrationService.R6.cs ValidateProfileAsync and EnsureApprovableAsync (check)", "CalibrationExtensionBody.StandardExpiredReason and CalibrationExtensionView.StandardExpired", "calibration_record.standard_expired and standard_expired_reason (one migration, next free number)", "ExportCsvAsync appended column", "FoodCalibrationRows / FoodR8Packet columns", "event inventory.calibration.standard_expired"]
---

# FDA-30 - Reference standards: an expired standard needs a reason

## Requirement
A reference standard (certified thermometer, test weight, buffer, calibration source) is an asset with a certificate, expiry and calibration history; a calibration record names it; a calibration done with an expired standard is flagged. Acceptance (F2): selecting an expired standard warns and requires a reason; the flag shows on the record. Should (Pack-2). Effort S to M, risk Low to Medium. The product records and flags; it never decides that a calibration is valid or invalid and states no interval.

## Grounding
Re-read on main 9601c810 (G4 section 3). M275 already stores `standard_asset_id` and `standard_cert_expiry` (`M275_CalibrationRecordExtension.sql:51-52`, header lines 17-18 "the expired-standard warning is FDA-30"). The date is client-supplied on the extension (`CalibrationService.cs:20-22`, `R6.cs:293-294`); the standard asset has no expiry column. The late-entry rule is the pattern (`R6.cs:74-86`, `ck_calibration_record_late`). The record is a draft until approved (`RecordAsync`, `EditAsync`, `ApproveAsync` under `LockedAsync` FOR UPDATE) and sealed by the generic seal trigger (M275 lines 29-33), so new columns are sealed automatically. Corrections to Run 15: no M340; another organization's standard answers 422 `standard_not_an_instrument`, not 404; reason length follows 3 to 500.

## Design
- Applies only where the calibration profile applies at the instrument's site; elsewhere nothing changes (PD1).
- Effective expiry = the earlier of `extension.standardCertExpiry` and the `next_due` of the standard's own latest approved non-fail calibration with `performed_on` on or before the record's performed date; none = "not recorded", no flag. Expired = effective expiry before the performed date (site-local date of `occurred_at`); the expiry day itself is valid.
- Expired without `extension.standardExpiredReason` (3 to 500 characters): 422 `standard_expired_reason_required`, nothing stored. With a reason: `standard_expired = true` and the reason stored. Not expired: flag false, a reason sent is dropped. Never blocks the record.
- Re-checked in the approving transaction: newly expired without a reason is refused; a stored flag is never cleared at approval. A correction is a superseding record (PD26).
- Show: view banner "Reference standard expired at the time of calibration" with the reason, or "Standard expiry not recorded"; CSV column `standard_expired` appended after the existing columns at a profile site filter; instrument packet columns. Event `inventory.calibration.standard_expired`. One migration: `standard_expired boolean NOT NULL DEFAULT false`, `standard_expired_reason text`, `ck_calibration_record_standard_expired`.
- Person only (existing guards run first).

## SME lens notes
AI persona lenses, not experts; no compliance sign-off. Metrology lens: the date that matters is when the work was done, not when the form was saved [SME]. Do not block: the calibration happened, so record it with the flag [SME]. A blank date must not switch the check off when the standard has its own record in the system (RS-R6-2).

## Acceptance

### FDA-30-AC1: expired standard needs a reason; current or unrecorded gives no flag
- **Given** organization Alpha (synthetic), a profile site, standard thermometer S-1 with certificate expiry 2027-01-31 entered on the record, T-1 calibrated on 2027-02-10 (site date), standard S-2 with expiry 2027-12-31 and standard S-3 with no date and no calibration of its own
- **When** Dana Ortiz saves the T-1 record with S-1 and no reason, then with reason "Replacement certificate on order", then saves records with S-2 and with S-3
- **Then** the first is 422 `standard_expired_reason_required` and nothing is stored, the second is stored with the flag and reason and the view shows "Reference standard expired at the time of calibration", S-2 is not flagged, S-3 is not flagged and shows "Standard expiry not recorded", and `inventory.calibration.standard_expired` is audited once for the second save

### FDA-30-AC2: the standard's own record decides when the date is blank; approval never clears
- **Given** S-4 whose latest approved calibration (2026-06-01) has next due 2027-01-15, a T-1 record performed 2027-02-10 naming S-4 with no certificate date, and an approver Wei Chen who is neither performer nor recorder
- **When** Dana saves without a reason, then with a reason; then a backdated approved record for S-4 with next due 2027-12-31 is added and Wei approves the T-1 record
- **Then** the first save is 422, the second stores the flag (source `standard_record`), approval keeps the flag and reason (it is never cleared at approval), and a record saved before the reason existed cannot be approved without it (422, nothing approved)

### FDA-30-AC3: actors, tenant isolation and replay (negative and control)
- **Given** an API key, an automation rule, an import and a sync caller; organization Bravo's standard S-9 and an Alpha user; a create with operation id OP-5
- **When** each non-person caller creates a record naming an expired standard, Alpha names S-9, and Dana sends the OP-5 create twice and two other creates at once for S-1
- **Then** each non-person caller is refused 403 `regulated_action_person_only` with the existing refusal row and nothing stored, naming S-9 is 422 `standard_not_an_instrument` (same body as an unknown id), the replay gives one record and one `inventory.calibration.recorded` row, the concurrent creates give two records each with its own check, and control: naming S-1 works

## Deferred (Run 16, Orchestrator ruling 2026-12-05)
- Optional round R6 is NOT-GO (Orchestrator ruling after the R5 STOP IDLE at a8e11da8; reason: time and repeated pauses; R6 was optional). No code, no migration and no acceptance cases in this run; the item stays deferred to a later run.
