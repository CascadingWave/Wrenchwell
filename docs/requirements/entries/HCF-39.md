---
id: HCF-39
title: "Retention: keep default, licensee period with typed source"
module: "Pack B2 Healthcare facilities (HCF)"
priority: Must
phase: run13b
slice: "R4/H"
round: "R4"
status: Resolved
source: "F6 file row HCF-39 (WOM-49, PLT-23, D10, D10a); grounding G4 (HCF-39); Run 13b Addendum HR26"
tag: PARTIAL
decisions: ["HR26", "HR1", "D10", "D10a"]
owner-overlap: "HCF-40 (packet retention section), HCF-41 (access log retention), HCF-42 (no user delete), R1 to R3 record types"
screens: ["Retention policies admin (existing)", "Pack screen: retention note"]
components: ["RetentionService.ProposeAsync (Retention/RetentionService.cs:230)", "RetentionPoliciesPackHandler (Retention/RetentionPoliciesPackHandler.cs:17)", "legal hold (RetentionService.cs:1022)"]
---

# HCF-39 - Retention: keep default, licensee period with typed source

## Requirement

**Retention.** The collected source states no retention period for any record in this pack, so the pack ships no retention default other than keep, with legal hold available. The licensee sets a period per record type (impairment, test, fire watch log, agency inspection, plan revision) and must type its source. No user delete inside the period.

Priority (F6): Must (Pack-1). Source (F6): WOM-49, PLT-23, D10, D10a.

## Grounding

Tag: PARTIAL (REUSE plus one rule). Pack record types register with `purge:false`; pack slots exist (`Retention/RetentionPoliciesPackHandler.cs:17`, Fleet `fleet.pack.json:3249`); licensee period `RetentionService.cs:230`, citation required only for basis `regulation` (`:240`); second-person approve `:559`; floor acknowledgment `:377`; legal hold `:1022`; default after expiry keep (D10a, `:89-97`); no DELETE route or grant (WW002).

## Design

- DATA: NO `retention_policies` slot for any HCF type; flag `retention.require_source: true` on every HCF record type and the plan document kind.
- CODE: in `ProposeAsync`, when the record type's pack data carries `retention.require_source`, a blank `SourceCitation` is refused 422 on `sourceCitation` ("Type the source of this period.") whatever the basis. Anchors: `own_event` closed events; plan revisions by the document kind's retention type at supersede date.
- Access log: audit is never purged in the product, so the access log is kept at least as long as any record it touched; a test pins no delete grant. Disclosed as keep, not a computed period.
- No migration.

## Acceptance

### HCF-39-AC1: No period ships and the default is keep
- **Given** a fresh Alpha organization with the Healthcare pack on
- **When** an administrator lists retention policies, and the nightly retention pass runs over a closed `hcf_agency_inspection` dated 2019-01-01
- **Then** no policy exists for HCF types, nothing is purged or marked expired, and the record stays readable

### HCF-39-AC2: A licensee period needs its own typed source
- **Given** the record type `hcf_agency_inspection` flagged `retention.require_source`
- **When** Hannah Pruitt proposes 10 years basis `company_policy` with an empty source, then with "Facility records policy RP-4"
- **Then** empty: 422 on `sourceCitation`; typed: proposed, and active only after a second administrator approves (`:559`)

### HCF-39-AC3: Legal hold keeps a record
- **Given** an approved 10-year period and a legal hold on one agency record
- **When** the pass runs after the period
- **Then** the held record is kept; the hold, actor and reason are in the audit log

### HCF-39-AC4: No user delete inside the period
- **Given** a record inside its period
- **When** a user, an API key and a direct SQL delete as the app role each try to delete
- **Then** no DELETE route exists (404 or 405), the grant is absent (permission denied), the record remains

### HCF-39-AC5: Cross-org and unknown ids
- **Given** Bravo's administrator
- **When** proposes a period for Alpha's record type id, and approves Alpha's proposal
- **Then** 404 with the unknown-id body for both; NC1 Alpha 201; NC2 Bravo proposes for its own type 201

### HCF-39-AC6: Replay and concurrency
- **Given** proposal with operation id OP-31, and two administrators approving the same proposal at once
- **When** the proposal is sent twice and both approve
- **Then** one proposal; one approval wins, the other 409

## Deviations and open points

Typed source is required for every basis on HCF types (lean: yes; carried question in G4). Alternative: only regulation and contract. Confirm.

## Build notes (Run 13b R4)

Resolved in round R4 (commit 3c10cb10 red-first tests and the R4 close commit); tests in backend/tests/Wrenchwell.Tests.Integration/Run13b/HealthcareR4*Tests.cs, HealthcareFx13bTests.cs, Tests.Structural/Run13bRoundR4Tests.cs and Run13bFx13bTests.cs (FX13b-7, 8 and 9 are test-stability items edited in the named tests; FX13b-10 regenerated the data dictionary). Forks F1560 to F1565 in the run status file.
