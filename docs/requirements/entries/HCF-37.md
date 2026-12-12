---
id: HCF-37
title: "Agency inspection companion record with certificate replacement"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-37 (WOM-50, PMS-22, D11); grounding G4 (HCF-37); Run 13b Addendum HR23, HR1, HR2"
tag: PARTIAL
decisions: ["HR23", "HR1", "HR2", "HR28", "D11"]
owner-overlap: "HCF-38 (findings), HCF-40 (packet section agency_inspections), HCF-41 (auditor scope reads pack records), HCF-42 (addenda only), core WOM-50 tracker"
screens: ["Agency inspections list and detail (pack screen)", "Certificate replace dialog", "Tracker instance (existing)"]
components: ["InspectionService (Scheduling/InspectionService.cs:33)", "AddAddendumAsync (:496)", "Pack record type hcf_agency_inspection", "pack_record_link kind inspection (M113:29)", "PackPmDefinitions (:113)"]
---

# HCF-37 - Agency inspection companion record with certificate replacement

## Requirement

**State or local fire agency inspection record.** An instance of the core regulatory inspection tracker with its fields (requirement, authority, frequency, due date, performed date, inspector, result, certificate document, expiry, next due). The authority starts with "State or local fire control agency" and the requirement reads as written evidence of regular inspection and approval. The frequency is the licensee's, with its own source. The certificate is stored as the written evidence; a replacement document is added, never overwriting the original.

Priority (F6): Must (Pack-1). Source (F6): REG [V] 482.41(b)(6); WOM-50, PMS-22, D11.

## Grounding

Tag: PARTIAL. Tracker built: `Scheduling/InspectionService.cs:33`; instance fields `Data/HandWritten/Run4Inspections.cs:18-58`; PM carries Regulatory, Authority, RequirementText, CertificateRequired (`Scheduling.Contracts/PmContracts.cs:296`, `PackPmDefinitions.cs:125-127`); a pass needs certificate number and expiry (`InspectionService.cs:280`). Replacement is built: `AddAddendumAsync :496`, kind `certificate_attached` with file (`:503,512`), reason (`:509`), effective date; the sealed instance is unchanged. The tracker has no person-only guard (not found by `RegulatedActorGuard|ProtectedAttributeGuard` in `InspectionService.cs`; `Me` falls back to a system actor at `:62`). A pack PM definition without an interval is skipped (`PackPmDefinitions.cs:113`). Cover sheet, auditor scope and the packet read pack records, not tracker instances.

## Design

- DATA: regulated pack record type `hcf_agency_inspection` (person-only, addenda only, closing status `filed`), linked to the tracker instance by `pack_record_link` kind `inspection`. Fields: `authority` (starter "State or local fire control agency"), `requirement_label` ("Evidence of agency inspection and approval"; 482.41(b)(6) wording only in `citation`), `inspection_date`, `inspector`, `certificate_number`, `valid_through`, `certificate_file`, `licensee_frequency_source` (typed, required before the tracker PM is saved), `replacement_reason` on a replacement addendum.
- CODE: (a) person-only wording on the companion and on tracker addenda of a pack-linked instance; (b) `licensee_frequency: true` in `pm_definitions` creating a DRAFT PM only if `PmScheduleService` accepts a trigger-less draft (NOT verified; verify first), else the starter is a read-only line on the pack screen and the licensee builds the PM on the normal form (regulated gate with citation, effective date and hard maximum already exists).
- No frequency shipped (HR1, HR2). No migration.
- Tenant: foreign inspection id 404; a certificate file id of another organization rejected 422.

## Acceptance

### HCF-37-AC1: Replacement certificate keeps the original
- **Given** an agency inspection record for Main Hospital (State Fire Marshal's Office, Region 4, synthetic) filed 2026-10-12 with certificate AGY-2026-0113 valid through 2027-10-31
- **When** Hannah Pruitt replaces the certificate on 2026-11-02 with a scan that has all pages, reason "Original scan missed page 2"
- **Then** both files stay on the record with dates and the reason, the original is unchanged, the record shows two certificate entries, and one addendum audit row exists

### HCF-37-AC2: A pass without certificate number and expiry is refused
- **Given** a tracker instance for the same requirement
- **When** Hannah marks pass with no certificate number
- **Then** 422 as built (`InspectionService.cs:280`), nothing written

### HCF-37-AC3: Non-person sources refused on the companion record
- **Given** a draft `hcf_agency_inspection`
- **When** a rule, an import, sync, ai and an API key each try to file it or add a certificate addendum
- **Then** each refused with `regulated_action_person_only`, one refusal row each, record unchanged

### HCF-37-AC4: Licensee frequency needs its own source
- **Given** the licensee creates the tracker PM for agency inspection
- **When** it saves with `licensee_frequency_source` empty, then with "Facility policy FP-12 (typed)" and an effective date
- **Then** empty: 422 naming the field; typed: saved, no interval is present in shipped content (structure test asserts none)

### HCF-37-AC5: Cross-org and unseen-site controls
- **Given** Bravo's administrator, Omar Haddad (North Annex only), an unknown uuid, and a file id from Bravo
- **When** each reads Alpha's record or attaches Bravo's file
- **Then** 404 with one identical body for the reads; 422 for the foreign file; NC1: Hannah 200; NC2: Bravo reads own 200

### HCF-37-AC6: Replay
- **Given** a certificate replacement with operation id OP-9
- **When** it is sent three times
- **Then** one addendum and one audit row; later answers equal the first

## Deviations and open points

Spec section 13 item 3 (trigger-less draft not verified) applies. The core tracker keeps its current behaviour outside pack-linked instances.

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
