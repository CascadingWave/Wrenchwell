---
id: FDA-28
title: "Out-of-tolerance handling: out of service, notice, return refused without a pass"
module: "Pack D Food (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R6"
status: Resolved
source: "F2 file row FDA-28 (F2.5); grounding G5 (FDA-28); Addendum PD10, PD26"
tag: PARTIAL
decisions: ["PD26", "PD10", "WOM-47", "AST-30", "INV-34 (not built)"]
owner-overlap: "FDA-26 and FDA-27 (the record and runs), FDA-25 (a fail does not complete the PM), FDA-32 (R7 at_vendor on the same gate), FDA-39 and FDA-41 (R7 corrective action and the offered draft), FDA-56 (R8 guards)"
screens: ["inventory/calibration/:id (approve result)", "assets/:id (out of service reason, return)", "notifications"]
components: ["CalibrationService.ApproveAsync (out of service and notice in the approving transaction)", "OutOfServiceSources.Calibration and asset_status_event.reason_key (M307)", "IReturnToServiceGate.EnsureCalibrationPassedAsync with IReturnCalibrationRule seam", "IInstrumentCalibration.ReturnFactsAsync", "notification type food_calibration_out_of_tolerance", "IAudienceNotifier"]
---

# FDA-28 - Out-of-tolerance handling

## Requirement

If the as-found result is out of tolerance, the instrument status becomes out of service with reason "out of calibration" (AST-15, WOM-47), it cannot be checked out (AST-30), the food safety role is notified, and a corrective action draft is offered (FDA-41). The system does not decide what happens to product made while the instrument was out; a named person decides (FDA-39). Return to service needs the sign-off in WOM-47. Acceptance (F2): an out-of-tolerance entry sets the status and sends the notice in the same transaction; setting it back to in service without a passing calibration is refused. Priority: Must (Pack-1). Source: 21 CFR 117.150(a)(2)(iii), (iv), 117.165(a)(1) as cited in F2; WOM-47; AST-30.

## Grounding

Tag: PARTIAL. Source: G5 FDA-28, re-verified.

- On approval of a non-pass record one corrective work order is raised and an impact list is computed at read (`CalibrationService.ApproveAsync`, `:237-276`, `ImpactAsync` `:467-496`, re-read). No status effect, no notice (no `IAudienceNotifier` in the service).
- Out-of-service primitive: `OutOfServiceService.SetByCheckAsync` is person only, locks the asset row, closed source list also a DB CHECK (`Assets/EquipmentR12.cs:185-241`; `M125_OutOfServiceByCheckSources.sql:12-20`, re-read). Check-out is already refused for an out-of-service asset (`Assets/Custody.cs:239-240`, re-read): the AST-30 block is met by the status. INV-34 "at vendor" is not built.
- Return paths: `AssetService.Status.cs:150,384`, `AssetService.WorkOrderDowntime.cs:36`, `EquipmentR12.cs:398`; no gate reads the calibration record.

## Design

- In `ApproveAsync`'s transaction, when the site's profile sets `out_of_tolerance.set_out_of_service` and any point's as-found is out (result fail or adjusted): `SetByCheckAsync` with the new source `calibration` and reason key `out_of_calibration` (text "Out of calibration: CAL-number"), then `IAudienceNotifier` with `food_calibration_out_of_tolerance` (food safety role, else site Administrators; dedupe `calibration_oot:<id>`), then audit `inventory.calibration.out_of_service_set`. A failure of any step rolls the approval back. The approval response carries `outOfTolerance` and the status event id; the corrective action draft is R7's (a person presses the offer, FDA-41).
- Wording is "calibration found outside the recorded tolerance"; nothing says a control failed; nothing decides about product.
- Return gate: `EnsureCalibrationPassedAsync` after `EnsureNoOpenOrderAsync` at the four return call sites; rule `PassingCalibrationRule` refuses 409 `return_requires_calibration` (one `assets.returntoservice.refused` row, own unit) when the latest approved record is a fail, or an `out_of_calibration` episode has no approved pass or adjusted record at or after its start (an adjusted record that started the episode counts: its as-left was in tolerance; the return still needs the WOM-47 sign-off). No override. R7 adds an `at_vendor` rule on the same seam.
- A non-person approval cannot seal an out-of-tolerance record: `SetByCheckAsync` refuses it (one audited row) and the approval rolls back. The wider person-only guards on the calibration writers are R8 (FDA-56).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Calibration lens (Anil Raman persona): the impact list depends on the instrument being named on records; it is a tool, not a conclusion, and the screen must say so [SME]. Safety lens (Walter Fontaine persona): the product must not decide what happens to product made while the instrument was out; a named person does [SME]. Floor lens (Rosalie Thibodeaux persona): one clear notice, not three [SME].

## Acceptance

### FDA-28-AC1: out of service and the notice land together
- **Given** Alpha (Bayou Foods, synthetic), Plant 1, the Food pack on with its profile, TH-12 in service, and a draft record whose point 1 as-found is outside its tolerance (result fail), recorded by Dana Ortiz, and Wei Chen
- **When** Wei approves the record
- **Then** in one transaction the record seals, TH-12 becomes out of service with source `calibration`, reason key `out_of_calibration` and the record number in the text, one notice `food_calibration_out_of_tolerance` reaches Lena Hart (food safety role), the one corrective work order is raised, and a custody check-out of TH-12 is refused 409

### FDA-28-AC2: return is refused without a pass, allowed after one (negative control)
- **Given** TH-12 out of service for calibration, no later approved record
- **When** Tomas Reyes tries to return it to service by the status route, by the reactivate route and by the downtime sign-off; then Dana records a new calibration that passes, Wei approves it, and Tomas returns the asset with the sign-off
- **Then** the three attempts are 409 `return_requires_calibration` with one refusal row each and the status unchanged; after the passing record the return succeeds with the WOM-47 sign-off; a person who tries to return after only an unrelated record gets the same refusal

### FDA-28-AC3: atomicity
- **Given** the notice type missing at the site and the notifier set to fail for the test, and a record with an out-of-tolerance point
- **When** Wei approves
- **Then** the whole approval rolls back: the record is still a draft, TH-12 is still in service, no notice, no corrective order, no audit row of approval; with the notice type missing but the notifier working, the notice goes to the site's Administrators and the approval commits

### FDA-28-AC4: replay and concurrency
- **Given** the same draft record and two approvers
- **When** both approve at the same instant, then the approve call is replayed
- **Then** one approval wins, the other answers 409 `calibration_invalid_transition`, and exactly one status event, one notice, one corrective order and one `out_of_service_set` audit row exist; an instrument already out of service for another reason gets no second episode and the audit row says `already_out_of_service`

### FDA-28-AC5: actors and tenant isolation with a control
- **Given** an API key service account acting for Alpha who tries to approve the out-of-tolerance record, Nadia Cole (administrator of Bravo, her own TH-12) and Ravi Menon (Alpha, Plant 2 only)
- **When** the API key approves, Nadia approves a Bravo out-of-tolerance record, and Ravi reads Alpha's TH-12 status and notice
- **Then** the API key approval is refused by the out-of-service step with one audited refusal row and nothing is sealed; Nadia's approval affects only Bravo's instrument and notices only Bravo's audience; Ravi gets 404; control: Wei Chen at Plant 1 approves, 200

## Resolution (Run 15 R6)
Resolved in the Run 15 R6 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R6 STOP IDLE); evidence: tests FDA28_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
