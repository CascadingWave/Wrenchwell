---
id: FDA-26
title: "Calibration record: occurred-at, procedure, reference standard, as-found and as-left"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-26 (F2.5); grounding G5 (FDA-26); Addendum PD26"
tag: PARTIAL
decisions: ["PD26", "PD10", "WOM-42", "FD1", "R-EXT (extend core, no fork)"]
owner-overlap: "FDA-27 (tolerance runs), FDA-28 (out of tolerance), FDA-25 (PM completion), FDA-30 (R9 standard expiry warning), FDA-32 (R7 certificate columns), FDA-46 (R8 record quality), FDA-52 (R8 instrument packet), FDA-56 (R8 guards)"
screens: ["inventory/calibration/new", "inventory/calibration/:id"]
components: ["calibration_record and calibration_point additive columns (M305, M306)", "calibration_profile content key and CalibrationProfileReads", "CalibrationService (extended)", "GET /inventory/calibration/profile"]
---

# FDA-26 - Calibration record

## Requirement

The record stores: facility, instrument ID and tag as of that day, occurred-at and recorded-at, performer, method and procedure revision, as-found and as-left actual values with units, the reference standard used (its asset ID, certificate and certificate expiry), environmental condition if the procedure requires it, the tolerance used, and result. An accuracy check is a second record kind with the same fields. Acceptance (F2): a calibration cannot be completed without as-found values; "adjusted: no" is an explicit choice; the record is read-only after Closed and takes addenda only. Priority: Must (Pack-1). Source: 21 CFR 117.165(a)(1), 117.190(a)(4)(iv), 117.305(b), (c), (f) as cited in F2; WOM-48. Ruling R-EXT (PD26): extend the core record additively; a correction stays a superseding record, both visible.

## Grounding

Tag: PARTIAL. Source: G5 FDA-26, re-verified in full.

- `app.calibration_record` and `app.calibration_point` (`M065_Calibration.sql`): date only (`performed_on`), performer or provider, `standard_used` text 1..300, certificate reference and file, result computed (`CalibrationService.Result`, `:307-313`) and re-checked by trigger, `next_due`, draft to approved, approver never performer or recorder, sealed by `tg_calibration_record_sealed`, correction is a new record (`corrects_record_id`).
- Missing: an instant, a late flag, a procedure, a reference-standard asset, certificate expiry, environment, the explicit adjusted choice, a kind (`M065:75-95`; `CalibrationService.ValidateAsync`, `:324-389`).
- Parallel model: the `ald_calibration_record` pack record (HVAC) with the occurrence block; not reused, because status, reminders, KPI and RW-CM-02 read only the core table (R-FORK rejected).

## Design

- Additive columns on `calibration_record` (spec 3.3): `record_kind`, `occurred_at`, `late_entry`, `late_reason`, `procedure_document_revision_id`, `procedure_text`, `standard_asset_id`, `standard_cert_expiry`, `environment_text`, `adjustment_made`, `correction_reason`, `source_work_order_id`, `pm_cycle_id`, `profile_code`, `profile_version`. No `recorded_at` column: `created_at` (DB clock, immutable) is the recorded-at. `performed_on` is derived from `occurred_at` at profile sites.
- Required fields are data: the `calibration_profile` of the pack in force at the instrument's site lists them per kind (occurred-at, procedure, reference standard, adjustment choice, as-left for calibration; environment when the protected setting says so). With the pack off the existing service is unchanged.
- Late entry: late when recorded-at minus occurred-at exceeds `workorders.late_margin_minutes` (WOM-42 rule, no new key); a late record needs a reason; future beyond the runner's tolerance is 422.
- Approval additionally refuses a missing profile field with the list; sealing is the existing trigger plus the new columns. A correction is a new record with `corrects_record_id` and a `correction_reason`; both stay visible; status reads the latest approved by performed date then approval time.
- Kind `accuracy_check`: same fields, as-left and the adjustment choice optional; status takes next due from the latest `calibration` record only and treats a failed latest record of either kind as overdue.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Calibration lens (Anil Raman persona): keep occurred-at, not save time, and as-found before adjustment; a record with only pass or fail is useless for trend work [SME]. Floor lens (Rosalie Thibodeaux persona): fewer fields on a routine check, so as-found and as-left are required for calibration only [SME]. Safety lens (Walter Fontaine persona): a wrong tolerance is fixed by a new record, never an edit [SME].

## Acceptance

### FDA-26-AC1: required fields are enforced at approval, from data
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, the Food pack on with its profile, reference thermometer REF-01 (a flagged instrument), and a draft record for TH-12 by Dana Ortiz with occurred-at 2027-02-27 09:10, method "CAL-01 rev 3", standard REF-01 (certificate expiry 2027-09-30), one point, adjustment choice not yet set
- **When** Wei Chen tries to approve, then Dana sets "adjusted: no" and Wei approves
- **Then** the first answer is 422 naming `adjustment_choice_required`, nothing is sealed; after the choice the record seals, shows occurred-at in site time, recorded-at from the DB clock, and the standard as REF-01 with its expiry

### FDA-26-AC2: late entry and a client-supplied recorded-at (negative)
- **Given** the late margin rule at 15 minutes and Dana saving at 15:00 for work done at 09:10
- **When** she saves without a late reason, then with "Round done in cooler, no signal", and sends a body field `recordedAt` of 09:15
- **Then** the first save is 422 `late_reason_required`, the second stores `late_entry` true with the reason, and the `recordedAt` body field is ignored (recorded-at is `created_at`, DB clock)

### FDA-26-AC3: a sealed record is read-only and a correction is a new record
- **Given** the approved record CAL-000123 with a wrong tolerance
- **When** Dana edits it, a direct database update of a column is attempted as the application role, and Dana records a correction naming CAL-000123 with the reason "Tolerance entered from the wrong spec sheet"
- **Then** the edit is 409 `calibration_sealed`, the database update is rejected by the seal trigger, the correction is a new draft whose `corrects_record_id` is CAL-000123 and which needs its reason (422 `correction_reason_required` without it); after approval both records are visible, the original shows "corrected by", and status follows the later one

### FDA-26-AC4: the performer cannot approve (negative control)
- **Given** a draft recorded by Dana with performer Dana, and Tomas Reyes who edited one point
- **When** Dana and Tomas each try to approve
- **Then** both are refused 409 `approver_is_performer`; Wei Chen (no part in it) approves

### FDA-26-AC5: forged references, replay and tenant isolation
- **Given** a record body whose `standardAssetId` is a Bravo instrument id, a `correctsRecordId` of a Bravo record, and Nadia Cole (administrator of Bravo)
- **When** Dana posts the body, Nadia reads CAL-000123, and the approve call is sent twice at once
- **Then** the foreign ids are refused (404 or 422, never stored; the composite keys also fail at the database), Nadia gets 404, exactly one approval seals and the other answers 409; control: Wei at Plant 1 reads the record, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA26_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
