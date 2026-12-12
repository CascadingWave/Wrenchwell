---
id: HCF-18
title: "Outside-party tests"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Should
phase: run13b
slice: "F6"
round: "R1"
status: Resolved
source: "F6 file row HCF-18 (WOM-48, AST-19, PLT-31; INF; SME:WF, MD; LENS); grounding G2 (HCF-18); Addendum HR5 pattern, HR26"
tag: PARTIAL
decisions: ["HR1", "HR5", "HR26", "D2a", "D12", "WOM-30"]
owner-overlap: "HCF-16 (inspection records), HCF-24 (restoration test evidence, R2), HCF-40 (packet includes report, R4), HCF-42 (addenda only, R4)"
screens: ["Outside-party tests list and form (healthcare/outside-tests)"]
components: ["record type hcf_outside_test and layout (content)", "signature slot Accepted by (content)", "pack record service and RegulatedActorGate (as built)"]
---

# HCF-18 - Outside-party tests

## Requirement

A test record can be marked "performed by an outside party": company, person, date, report attached, and who at the customer accepted it. The attached report is stored with the record and appears in the packet (HCF-40). The product does not read or judge the report.

Priority (F6): Should (Pack-1).

## Grounding

Tag: PARTIAL. Reuse: pack records, link kinds, signature slots, `document_ref`. Net-new: the record type (data) with an acceptance slot.
- Tracker: `RecordInspectionResult` (`Scheduling.Contracts/InspectionContracts.cs:83-85`) has `PerformedByKind` internal|contractor, `InspectorName`, `InspectorCompany`, `CertificateFileId`, certificate addendum (`InspectionService.cs:503`), second-person seal; regulatory PMs only.
- Checklist inspection record: inspector user only, no company, no report file (`Checklists.cs:368-440`).
- Pack-data pattern: Fleet layout `person_kind` employee|outside with `outside_name` and `outside_entity` via `required_when` (`fleet.pack.json:2120-2150`, `:2274-2290`). HVAC contractor handling is code and pack-own tables, not reusable.
- `pack_record_link` kinds include `inspection`, `work_order`, `asset`, `document` (M113:29); layout `signature_slot_rules`; layout key `failure_work_order` (Fleet).

## Design

- Record type `hcf_outside_test` (regulated, closes on acceptance, addenda only, person-only by the regulated guard, simple signature D12). Layout v1 fields: `asset` asset_ref (life-safety class), `company` text (required), `person` text (required), `performed_at` datetime (occurrence block with late entry reason), `result` choice `pass|fail|nothing_found` (no default), `report` document_ref (required to close), `accepted_by` user_ref (slot "Accepted by", licensee-named role, never the recorder; separation by `excluded_sets` recorder), `note`. Links to the work order and to an inspection record.
- "The product does not read or judge the report" is a notice statement (`turns_on` help). A failed result uses `failure_work_order` (Fleet pattern) to create a follow-up work order.
- Disclosed: the acceptance is a simple signature, not an approval queue; an acceptance by the recorder is refused (HR12-style separation, same set pattern).
- Audit: `pack_record.created`, `pack_record.signed`, `pack_record.closed`, addendum events. Permissions: `pack_records.create` to record, a role named in the pack setting to accept. Foreign ids 404. Concurrency: row version; accepting twice at once yields one signature (unique slot).
- Retention: keep (HCF-39 owner). No migration.

## Acceptance

### HCF-18-AC1: record, attach, accept
- **Given** Alpha, asset "Generator G1" (life-safety flag), Marcus recording and Ines named as acceptor, and an uploaded PDF "Vendor load test 2026-11-24"
- **When** Marcus creates `hcf_outside_test` `{asset: G1, company: "Northline Power", person: "R. Dube", performed_at: 2026-11-24 09:00, result: pass, report}` and Ines signs "Accepted by"
- **Then** the record closes; `pack_record.created`, `pack_record.signed` and `pack_record.closed` are audited; the report is linked; occurred-at is 2026-11-24 even if entered on 2026-11-27 (late flag and reason required)

### HCF-18-AC2: the recorder cannot accept
- **Given** the open record and Marcus as recorder
- **When** Marcus tries to sign "Accepted by"
- **Then** refused (same person); the record stays open

### HCF-18-AC3: no report, no close (negative)
- **Given** a record with result `pass` and no report
- **When** Ines signs
- **Then** 422 `report` required; the record stays open

### HCF-18-AC4: failure creates a follow-up work order
- **Given** result `fail` and `failure_work_order` configured
- **When** the record is saved
- **Then** a linked work order exists; the record cannot be edited after closing, only given an addendum

### HCF-18-AC5: non-person paths refused
- **Given** an API key and a rule action
- **When** each tries to create or sign an outside test
- **Then** refused and audited; no record exists

### HCF-18-AC6: cross-organization control
- **Given** a Bravo user and the Alpha record id
- **When** Bravo reads it or its report document
- **Then** 404 same body as an unknown id for both; control: Bravo reads its own record, 200

### HCF-18-AC7: replay
- **Given** a create with operation key `ot-0001`
- **When** sent 3 times
- **Then** one record

## Deferred

How hospitals accept a vendor report today (signature, upload, both): F6 open question; both are supported.

## Build notes (Run 13b R1)

Resolved in round R1 (commits 6e3a6010 tests, 74efb2c6 code and the R1 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR1*Tests.cs and Tests.Structural/Run13bRoundR1Tests.cs, HealthcarePackStructureOnlyTests.cs. Record type code hcf_outside_party_test (RC3, F1501); the follow-up work order is created as the recorder, who needs work_orders.create (F1532).
