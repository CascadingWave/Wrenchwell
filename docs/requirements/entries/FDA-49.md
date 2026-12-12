---
id: FDA-49
title: "Retention defaults as pack data"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-49; grounding G5 (FDA-49); Addendum PD24, PD27, PD30; spec R8 3.2"
tag: REUSE
decisions: ["PD24","PD27","D10","D10a","PEN-15","FD7","HR26"]
owner-overlap: "FDA-50 (slot 2), FDA-57 (pack-off keeps records), FDA-36 and FDA-39 (R7 record types), FDA-26 (R6 calibration)"
screens: ["admin/record-types/:code (retention)", "records/retention"]
components: ["retention_policies items","record_types[].retention","RetentionPoliciesPackHandler (as built)","Part 117 tripwire (R5)","FoodRecordQualityTests retention assertion"]
---

# FDA-49 - Retention defaults as pack data

## Requirement

Default retention for pack record types is at least 2 years after the record was prepared, per source; the customer can set longer. No user delete inside the period; legal hold applies; default after expiry is keep. The default and its citation are visible on the record type. Acceptance (F2): a record dated today shows a retention-until date computed from the source value; there is no delete action before it. Priority: Must (Pack-1). Source: 21 CFR 117.315(a)(1) (citation only); D10a.

## Grounding

- `retention_policies` items accept a core type with no pack (pack_code null passes `EnsureOwnTypeAsync`), refuse an unavailable anchor, a period below its floor, regulation basis with no floor; the same item again is a no-op, a changed one is version n+1 and cannot lower a floor (`Retention/PackContentHandlers.cs:171-180`; `RetentionPoliciesPackHandler.cs:60-140`, re-read).
- `calibration_record` and `calibration_point` are registered retention types, regulated, `purge: false` (`Data/Seed/system-seed.json:282-283`, per grounding).
- The Part 117 section tripwire is not in the manifest validation today (`PackManifestValidation.cs:44,60`, re-read); R5 adds it.

## Design

- One slot-1 policy per Food pack record type (except the two reference types) and one on `calibration_record` with class filter = the Food instrument class: period 2 year, basis regulation, floor 2 year, anchor `created`, `citation` the F2 source, `effective_from`. The figure is DATA, labelled `unverified` until the release gate (owed human check HC2); no number 2 in code.
- The record type screen shows each default with its citation and the unverified label.
- A customer lengthens by a new slot version with a larger period (audited); shortening below the floor is 409 `retention_below_floor` until the floor acknowledgment (PEN-15). Default after expiry is keep; legal hold stops any purge.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): the number must be visible on the type and traceable to a citation, and shipped as data so counsel can change it [SME]. Counsel lens placeholder has no field experience; the figure is unverified until a person checks the primary source.

## Acceptance

### FDA-49-AC1: retain-until is computed from the source value
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, a Food record type with the shipped policy (period 2 years, floor 2 years, anchor created) and a record created 2027-03-02
- **When** Aisha opens the record's retention panel
- **Then** it shows retain-until 2029-03-02 (site date), the citation text, the label "unverified", and no delete action before that date

### FDA-49-AC2: calibration records carry a policy too
- **Given** the policy slot on `calibration_record` filtered to the Food instrument class, an approved calibration of instrument T-101
- **When** the daily retention pass runs
- **Then** the record is stamped retain-until two years after its prepared date, is never purged (type is `purge: false`), and a calibration of a non-Food class asset gets no Food stamp

### FDA-49-AC3: shortening below the floor is refused (negative)
- **Given** Elena Ruiz with the Administrator role
- **When** she saves a slot version of 1 year, then again with the floor acknowledgment recorded
- **Then** the first is 409 `retention_below_floor` and nothing changes; with the acknowledgment the version is stored and audited with her reason; loading the same content file with a lower floor is refused `retention_floor_lowered`

### FDA-49-AC4: legal hold and replay
- **Given** a record inside its period and a legal hold on it; the content file loaded three times, twice at the same instant
- **When** the daily pass and the loads run
- **Then** the held record is not touched, loading the identical item is a no-op (one policy version), and no second version appears

### FDA-49-AC5: tenant isolation with a control
- **Given** Alpha's policy versions and Nadia Cole (Administrator of organization Bravo) with her own Food policy set
- **When** Nadia lists, reads and tries to lengthen Alpha's policy by id
- **Then** Alpha's policy is 404 for her (same body as unknown) and unchanged; control: Elena reads Alpha's, 200

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA49_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
