---
id: HCF-35
title: "Plan content check: five-element checklist, simple signatures, topics only"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-35 (WOM-51); grounding G4 (HCF-35); Run 13b Addendum HR22, HR27"
tag: REUSE
decisions: ["HR22", "HR27", "HR28", "HR29", "D12"]
owner-overlap: "HCF-34 (same plan), HCF-42 (regulated, sealed), HCF-40 (packet section plan_checklists)"
screens: ["Plan record: content check", "Sign dialog (simple signature)"]
components: ["Pack record type hcf_plan_checklist", "Layout field kinds (PackManifestValidation.cs:20)", "signature_level simple (safety_energy_control.pack.json:47)"]
---

# HCF-35 - Plan content check: five-element checklist, simple signatures, topics only

## Requirement

**Plan content check.** A checklist on the plan record with the five elements: prompt reporting of fires; extinguishing fires; protection of patients, personnel and guests; evacuation; cooperation with fire fighting authorities. Each element is answered "addressed in section ..." by the customer's reviewer, who signs and dates (simple signature). The product does not judge whether the plan is adequate and shows the words "checklist of topics only".

Priority (F6): Should (Pack-1). Source (F6): REG [V] 482.41(b)(5); WOM-51.

## Grounding

Tag: REUSE. Layout field kinds `Packs.Contracts/PackManifestValidation.cs:20`; `signature_level: simple` as `safety_energy_control.pack.json:47`; a header locks on the signature with the certify check `required_fields_missing` (`Assets/Documents.cs:306` remarks). Pack records are person-only when regulated (`SharedKernel/RegulatedActorGuard.cs:10-26`). `pack_record_link` kinds are work_order, inspection, pack_record (`M113_PackRecordLinksEntries.sql:29`): a link to a document revision is a layout field, not a link row.

## Design

- DATA: regulated pack record type `hcf_plan_checklist` (`purge:false`): fields `addressed_in_section_reporting`, `_extinguishing`, `_protection`, `_evacuation`, `_cooperation` (text, required), `plan_document_id`, `plan_revision_no`, `reviewer`, `reviewed_on`; banner text "Checklist of topics only. It does not judge whether the plan is adequate." CFR element wording only in `citation` 482.41(b)(5). No migration, no code.
- The structure test allow-lists the five element labels (they name "patients" as a topic) and scans for patient-data keys only.
- Sealed on signature; changes by addendum.

## Acceptance

### HCF-35-AC1: Reviewer answers five elements and signs
- **Given** plan revision 4 of Main Hospital and Dana Whitfield as reviewer
- **When** Dana enters a section reference for each of the five elements (for example "Section 3.2") and signs with a simple signature on 2026-11-28
- **Then** the record is signed and sealed with reviewer and date, the screen shows "Checklist of topics only", and no adequacy or verdict word appears anywhere

### HCF-35-AC2: An unanswered element blocks the signature
- **Given** the checklist with the "evacuation" element empty
- **When** Dana signs
- **Then** 422 `required_fields_missing` naming the element, nothing signed, one refusal audit row

### HCF-35-AC3: Non-person sources refused
- **Given** a draft checklist
- **When** a rule, an import row, a sync replay and an AI actor each try to sign
- **Then** each is refused with `regulated_action_person_only` and one `records.regulatedaction.refused` row each; the record is unchanged

### HCF-35-AC4: Correction after sealing is an addendum
- **Given** a signed checklist whose section reference for evacuation was wrong
- **When** Dana adds an addendum kind `field_change` with reason "Section renumbered in revision 4"
- **Then** the original value stays visible, the addendum shows with date, reason and actor, and no edit of the sealed value occurs

### HCF-35-AC5: Cross-org control
- **Given** Bravo's administrator and an unknown uuid
- **When** each reads Alpha's checklist
- **Then** 404 with one identical body; NC1: Alpha's Hannah Pruitt 200; NC2: Bravo reads its own 200

### HCF-35-AC6: Wording scan
- **Given** all strings of the record type, layout and the signed record export
- **When** the wording structure test runs
- **Then** none of: compliant, complies, compliance status, passed survey, a score

## Deviations and open points

None beyond the spec section 13.

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
