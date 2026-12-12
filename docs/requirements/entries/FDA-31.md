---
id: FDA-31
title: "Scan shows status"
module: "Pack D Food (FDA)"
priority: Should
phase: run15
slice: "F2"
round: "R7"
status: Resolved
source: "F2 file row FDA-31 (MOB-12, MOB-24 pattern; SME:RT); grounding G5 (FDA-31); Addendum PD1, PD32"
tag: PARTIAL
decisions: ["PD1", "PD32", "D4", "RR1"]
owner-overlap: "FDA-13 and FDA-14 (R6, clean-and-release pending read), FDA-24 and FDA-28 (R6, calibration status and out of service), FDA-04 (R5, food-contact flag), FDA-55 (R8, floor view)"
screens: ["labels/scan (landing chip row)"]
components: ["Labels LabelService.ResolveAsync", "ScanResult additive fields", "IInstrumentCalibration", "frontend features/labels/scan.ts"]
---

# FDA-31 - Scan shows status

## Requirement

**Scan shows status.** Scanning an instrument or equipment label (or typing its tag) shows a status chip: calibration in date, due soon, overdue or out of service; food-contact flag; clean-and-release pending. Colors are not the only signal (words as well). Acceptance (F2): from scan to status takes one screen and no extra taps. Priority: Should (Pack-1). Source: MOB-12, MOB-24 pattern; SME:RT.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- `ScanResult` carries holds, `AsOf`, procedures, out-of-service reason and since; no calibration, flag or release field (`Labels.Contracts/LabelContracts.cs:66-68`; built at `Labels/LabelService.cs:239-241`). Route `GET /scan/resolve` requires `assets.view` (`Api/Endpoints/LabelEndpoints.cs:44-45`); a site the caller cannot view is the unknown-asset 404 (`LabelService.cs:216-217`).
- Asset detail already reads calibration status for an instrument under `assets.view` through `IInstrumentCalibration` (`Assets/AssetService.Detail.cs:96-97`; `Inventory.Contracts/InventoryR4Contracts.cs:70-74`).
- Clean-and-release pending is R6 (FDA-13); the field stays null until R6 exposes its read.

## Design

- Additive optional fields after the existing ones: `CalibrationStatus` (null unless a measuring instrument), `Flags` (`{code,label}` of live pack flags), `ReleasePending` (bool or null). No new request.
- Frontend: one chip row on the scan landing with words: "Calibration in date", "Calibration due soon", "Calibration overdue", "Not calibrated yet", "Out of service" (existing banner), flag labels such as "Food contact", "Clean-and-release pending". Icon plus word, never colour alone.
- New fields only for a site where the food pack is on (PD1); existing fields unchanged for every tenant.
- Open check: the Labels project reaches the status through `Inventory.Contracts`; if an architecture test refuses it, read through the Assets seam.

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Floor lens (Rosalie Thibodeaux persona): gloves wet, one screen, words not only colours, nothing to tap before the status shows [SME]. Calibration lens (Anil Raman persona): an instrument with no calibration record must read "not calibrated yet", never "in date" [SME].

## Acceptance

### FDA-31-AC1: scan an instrument and see the status in words
- **Given** Alpha Foods (organization Alpha, synthetic), site Plant 1, a thermometer TH-114 flagged as a measuring instrument with next due in 40 days, and Tom Becker with `assets.view` at Plant 1
- **When** Tom scans TH-114's label
- **Then** one screen answers with the chips "Calibration in date" and no further request; with next due in 10 days it reads "Calibration due soon"; with next due yesterday "Calibration overdue"; with no approved record "Not calibrated yet"

### FDA-31-AC2: flags and pending release show, non-instrument shows none
- **Given** a filler FL-02 flagged food contact with a clean-and-release checklist open after a repair, and a pump PM-9 that is not an instrument
- **When** Tom scans each
- **Then** FL-02 shows "Food contact" and "Clean-and-release pending"; PM-9 has `CalibrationStatus` null and no calibration chip; with the food pack off at Plant 1 the three new fields are absent and the existing fields are unchanged

### FDA-31-AC3: another organization's tag and an invisible site (negative, isolation)
- **Given** Bravo Dairy (organization Bravo, synthetic) has an asset tagged TH-114, and Ravi Menon of Alpha is scoped to site Plant 2 only
- **When** Tom scans Bravo's tag text and Ravi scans TH-114 of Plant 1
- **Then** both get the same unknown-asset 404 body and no calibration, flag or release field is returned; control: Tom scanning his own TH-114 gets 200

## Resolution (Run 15 R7)
Resolved in the Run 15 R7 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R7 STOP IDLE); evidence: tests FDA31_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
