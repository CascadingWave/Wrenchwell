---
id: FDA-32
title: "External calibration"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-32 (REG 117.165(a)(1), 117.305(a); INV-34 pattern; SME:AR, GH); grounding G5 (FDA-32); Addendum PD26"
tag: PARTIAL
decisions: ["PD26", "PD1", "PD10", "D4"]
owner-overlap: "FDA-26 (R6, calibration record columns), FDA-28 (R6, out of service and return gate), FDA-31 (scan banner), FDA-52 (R8, instrument packet reads certificates)"
screens: ["inventory/calibrations/:id (certificate fields)", "assets/:id (send to vendor action)"]
components: ["Inventory CalibrationService (approve rules)", "POST /calibrations/instruments/{assetId}/send-out", "OutOfServiceService (reason at_vendor, source calibration)", "ReturnToServiceGate"]
---

# FDA-32 - External calibration

## Requirement

**External calibration.** A calibration done by a vendor stores the vendor, certificate document, certificate date and expiry, and the as-found and as-left values from the certificate. The in-house performer reviews the certificate and signs acceptance. Acceptance (F2): an instrument sent out shows "at vendor" status (INV-34 pattern) and is not offered for use; return requires a certificate. Priority: Should (Pack-1). Source: 21 CFR 117.165(a)(1), 117.305(a) (true copies allowed); INV-34; SME:AR, GH.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- The core record has `provider` text, `certificate_file_id` and points with as-found and as-left (`M065_Calibration.sql`); approval needs a certificate only when the org rule `CertificateRequired` is on; the approver is never the performer or recorder (`Inventory/CalibrationService.cs:236-249,277-285`).
- No certificate date or expiry column; "at vendor" is not an asset status (INV-34 not built; statuses `Assets.Contracts/AssetContracts.cs:6-11`). Per PD26 it is out of service with reason `at_vendor` (R6 owns the out-of-service source `calibration` and the return gate).

## Design

- Columns `certificate_date`, `certificate_expiry` on the draft record (M322, `IF NOT EXISTS`; seal at approval by the existing trigger).
- For a record with `provider` set at a food-pack site: approval needs the certificate file and both dates (422 `certificate_required`, 422 `certificate_dates_required`, 422 `certificate_dates_invalid` when expiry is before the date).
- `POST /calibrations/instruments/{assetId}/send-out` (`inventory.edit`, person only, operation id): vendor 2 to 200 characters; sets out of service with reason `at_vendor` through the R6 call; audit `inventory.calibration.sent_out`; idempotent while an `at_vendor` episode is open.
- Return only through the R6 gate with an approved vendor record that has certificate, dates and a pass or adjusted result, else 409 `return_requires_calibration`. The instrument cannot be used on a reading without a stated reason (existing rule); "not offered" is met this way and listed last in the picker labelled "at vendor" (spec RC6).
- The certificate is a file attached under RLS; the product stores it, never reads or judges it.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Calibration lens (Anil Raman persona): a vendor certificate is the vendor's statement; the in-house second person accepts it, so the approver must not be the person who entered the values [SME]. Storeroom lens (Gwendolyn Hebert persona): the expiry date is shown, never used to compute whether the instrument is good [SME].

## Acceptance

### FDA-32-AC1: send an instrument out and see it at vendor
- **Given** Alpha Foods, site Plant 1, pH meter PH-07 flagged as an instrument, in service, and Omar Haddad with `inventory.edit`
- **When** Omar sends PH-07 to vendor "Summit Metrology" with operation id OP-1
- **Then** PH-07 is out of service with reason `at_vendor`, the scan banner reads "At vendor: Summit Metrology", `inventory.calibration.sent_out` is audited with Omar's id, and sending again with OP-1 or while the episode is open answers 200 with no second episode or row

### FDA-32-AC2: return needs the certificate (negative)
- **Given** PH-07 at vendor and a draft calibration record naming provider "Summit Metrology" with points in tolerance and no certificate file
- **When** Lena Ruiz (a different person from the recorder) approves it, then attaches the certificate with date 2027-03-01 and expiry 2028-03-01 and approves again, then Omar tries to return PH-07 to service before the second approval
- **Then** the first approval is 422 `certificate_required`; if the certificate expiry were before its date the approval would be 422 `certificate_dates_invalid`; Lena's approval with valid dates seals; Omar (the recorder) approving is 409 `approver_is_performer`; the early return is 409 `return_requires_calibration`; after approval the return passes the gate

### FDA-32-AC3: tenant isolation with a control
- **Given** Bravo's administrator Nadia Cole and a certificate file of Alpha's record
- **When** Nadia calls send-out on PH-07 and requests the certificate file id of Alpha's record
- **Then** both answer the same 404 body and nothing changes; control: Omar reads the file, 200

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA32_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
