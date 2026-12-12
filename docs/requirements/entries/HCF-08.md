---
id: HCF-08
title: "Structure, not standards text and not frequencies"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-08 (PMS-19, WOM-13, PLT-37; REG [V] 482.41(e)(1); SME:WF); grounding G1 (HCF-08), G2 premise 4; Addendum HR1, HR2, HR29"
tag: PARTIAL
decisions: ["HR1", "HR2", "HR29", "RR4", "FL14"]
owner-overlap: "HCF-14 and HCF-15 (no frequency shipped), HCF-39 (retention keep), HCF-47 (claim-word scan, R3), HCF-31 (door items, R3)"
screens: []
components: ["PackManifestValidation loader patterns (two new)", "HealthcarePackStructureOnlyTests (new)", "frontend strings scan for core/strings/healthcare.ts"]
---

# HCF-08 - Structure, not standards text and not frequencies

## Requirement

The pack ships field layouts, empty inspection and test templates, the plan checklist (R4), door checklist items (R3), the 10-hour threshold (R2) and a retention default of keep. It ships NO NFPA text and NO test frequency; the licensee enters its own frequencies with its own source (HCF-14, HCF-15).

Priority (F6): Must (Pack-1).

## Grounding

Tag: PARTIAL. Reuse the tripwire framework and the structure-test pattern; net-new are two loader patterns, one test class and a no-frequency assertion.
- Loader tripwires apply only when `source == PackSource.Folder` and only OUTSIDE a property named `citation`: string longer than `MaxText` 400; `\b\d{2}\s*CFR\b|\b1910\.\d+`; `\b396\.\d+|\bappendix\s+A\b`; `\b8[24]\.\d{3}` (`Packs.Contracts/PackManifestValidation.cs:41-55` patterns, checks at about :941-947; re-verified on main 09ddf9dd). There is no pack branch.
- NOT caught today: a bare "482.41(b)(8)" without "CFR" and "NFPA 101 section 19.7.3" (verified from the regexes).
- `Tests.Structural/SafetyPackStructureOnlyTests.cs:162` scans every `*.pack.json` with its own key allow-list (`LaterKeys`); model for one pack: `HvacPackStructureOnlyTests.cs` (`Scan`, planted-violation control); strings scan model for `core/strings/refrigerant.ts`.
- No loader or test stops a shipped `pm_definitions` item from carrying an interval (G2 premise 4): Safety, Fleet and HVAC ship starter intervals; Healthcare must not. `Scheduling/PackPmDefinitions.cs:42-43` refuses a regulated definition with no hard maximum and citation, so shipping none is the only honest route (HR2).
- Retention default keep is built: `record_types[].retention = {keep:true, anchor_event, citation}` (no period allowed).

## Design

- Loader: add `\b482\.\d+` and an NFPA-section pattern (NFPA followed by a section, chapter or clause number) beside the Part 82/84 pattern, both skipped inside `citation`. The bare edition naming HCF-09 needs ("NFPA 99 and NFPA 101, 2012 editions") stays allowed because it has no clause number. Both patterns apply to every file; the Safety, Fleet and HVAC files carry neither (test pins this).
- Test class `HealthcarePackStructureOnlyTests` cloned from the HVAC one: structure-only scan, planted controls (NFPA clause, "482.41(b)(8)" in a label, 401-char string, wrong starter label), assertion that no shipped `pm_definitions` item exists with `interval_value`, `hard_max_value` or any trigger, and that the only numbers allowed in the file are the R2 hour-clock value and retention `keep`.
- HR29: a scan of pack content and frontend strings for patient-data keys (patient, mrn, diagnosis, dob); demo and sample data synthetic.
- Frequencies live only in tenant PMs (typed by the licensee, outside the pack tripwire). No migration, no route, no audit event (build-time and test-time guard).

## Acceptance

### HCF-08-AC1: shipped content has no frequency and no standards text
- **Given** `healthcare/healthcare.pack.json` as built
- **When** `HealthcarePackStructureOnlyTests.Scan` runs
- **Then** zero violations; no `pm_definitions` item carries an interval, `hard_max_value` or trigger; no string outside `citation` matches `482.\d+` or an NFPA clause pattern

### HCF-08-AC2: planted violations are caught (negative controls)
- **Given** four planted manifests: an item text "see 482.41(b)(8) for the limit", "NFPA 101 section 19.7.3", a 401-character string, a `pm_definitions` item with `interval_value: 1`
- **When** the loader validates each
- **Then** each is refused with its own path and reason; the same strings inside a property named `citation` are accepted

### HCF-08-AC3: edition naming stays allowed
- **Given** a notice statement "NFPA 99 and NFPA 101, 2012 editions, as named in the retrieved copy; confirm current"
- **When** the loader validates it
- **Then** accepted (no clause number)

### HCF-08-AC4: no patient data keys (HR29)
- **Given** the pack content and `core/strings/healthcare.ts`
- **When** the patient-key scan runs, with a planted layout field named `patient_name` as control
- **Then** the real files pass and the planted control fails

### HCF-08-AC5: existing packs unaffected (regression control)
- **Given** the Safety, Fleet and HVAC pack files
- **When** the two new patterns are applied
- **Then** none matches; their loader tests stay green

## Deferred

Pack-wide claim-word scan is HCF-47 (R3); here the claim words are only scanned for R1 content.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. AC3 is built to the stricter ruling RS-17 / F1503: an NFPA number (also a bare edition name) is accepted only inside a citation; the edition a licensee follows is its own hcf_code_edition record.
