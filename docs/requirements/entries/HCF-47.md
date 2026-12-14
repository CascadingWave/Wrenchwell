---
id: HCF-47
title: "Record, never certify: wording tripwire, titles and patient-data scan"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R3"
status: Resolved
source: "F6 row HCF-47; G1 HCF-47; Addendum HR27, HR29"
tag: PARTIAL
decisions: ["HR27","HR29","HR1","HCF-06"]
owner-overlap: "HCF-06 notice (R1), HCF-08 tripwire (R1), SafetyPackStructureOnlyTests, HvacPackStructureOnlyTests"
screens: ["All Healthcare screens, reports, exports"]
components: ["HealthcareWordingAndDataTests","core/strings/healthcare.ts","title tag convention"]
---

# HCF-47 - Record, never certify: wording tripwire, titles and patient-data scan

## Requirement

The product shows records on file, overdue, limit passed and similar facts. It never shows compliant, passed survey or a score implying legal status. Report and packet titles carry the applicability notice. Acceptance (F6): searching any pack screen or export for compliant or compliance status finds none as a product judgement. The pack also stores no patient information (HR29). Priority Must.

## Grounding

Tag: PARTIAL. Basis main 09ddf9dd, paths relative to `backend/src/<Project>`.

- Existing test-only scans: `SafetyPackStructureOnlyTests.cs:71`, `Run13RoundR4Tests.cs:162-175` (forbids "compliant" and "compliance status" over pack content, a report source and frontend files), `HvacPackStructureOnlyTests.cs:23` (with a negation exception), `LockoutRoutesCarryNoticeTests.cs:19,98`.
- Cover footer: `Reporting/CoverSheet.cs:24`; banner from layout data: `Reporting/DataPackageBuilder.cs:18,91`. No code puts a notice in a report title (not found by `applicability` in Reporting).
- Core string `compliancePage` (`frontend/src/app/core/strings/safety.ts:43`) is out of scope and passes.

## Design

Tests only plus a strings file. `HealthcareWordingAndDataTests`: forbidden whole words, no negation exception: compliant, complies, compliance status, passed survey, accredited, surveyor ready; no `%`, score or rating in report column or tile labels; scope is every non-`citation` string in `healthcare/*.pack.json`, `features/healthcare/**`, `core/strings/healthcare.ts`, Healthcare report source constants, export headers, notice text; planted controls must fail the scan. Title convention: each report `name` and tile `label` contains the tag "applicability notice", equal to the strings file. Patient-data scan: field codes, layout keys, list codes and demo data free of patient, mrn, medical_record, dob, birth, ssn, diagnos, insurance; prose labels scanned for identifier words only (the bare word patient is legal in citation-labelled plan topics, R4). Table-driven so rows added later are covered.

## Acceptance

### HCF-47-AC1: no verdict words (source acceptance)
- **Given** the shipped Healthcare content, frontend feature files, strings file, report sources and export headers
- **When** the structural test scans them
- **Then** none contains compliant, complies, compliance status, passed survey, accredited or surveyor ready outside a `citation` property

### HCF-47-AC2: the scan bites (negative control)
- **Given** a fixture string "All doors compliant" and another "Compliance status: 92%"
- **When** the scan runs over the fixture
- **Then** both fail the scan, proving it is not vacuous

### HCF-47-AC3: titles carry the notice
- **Given** report `Door exceptions (see applicability notice)` and a tile labelled "Doors needing attention (see applicability notice)"
- **When** the title test runs
- **Then** every report name and tile label contains the shared tag, and a definition without it fails

### HCF-47-AC4: no patient data
- **Given** the pack content and demo data
- **When** the patient-data scan runs and a fixture field `patient_mrn` is planted
- **Then** the real content passes and the planted field fails (cross-org control: demo data is the same synthetic set for every org)

## Deviations and open points

D5 in the round spec (bare `certified` not forbidden).

## Deferred

A runtime wording filter on licensee free text; core labels such as Safety and compliance (ruling for Owner, G1).

## Build notes (Run 13b R3)

Resolved in round R3 (commits 2b4c7dc8 red-first tests and the R3 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR3*Tests.cs, Tests.Structural/Run13bRoundR3Tests.cs and Tests.Unit/Healthcare/ValueCheckRulesTests.cs. Forks F1550 to F1558 in the run status file.
