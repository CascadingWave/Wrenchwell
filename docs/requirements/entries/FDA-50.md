---
id: FDA-50
title: "Retention for equipment-adequacy records (use discontinued)"
module: "Pack D Food F2 (FDA)"
priority: Must
phase: run15
slice: "F2"
round: "R8"
status: Resolved
source: "F2 row FDA-50; grounding G5 (FDA-50); Addendum PD30 (superseded anchor deferred); spec R8 3.2, 3.2.1, 3.2.2"
tag: PARTIAL
decisions: ["PD30","PD24","D10","AST-15","RR22 attribute-date anchor","Q11"]
owner-overlap: "FDA-49, FDA-26 (R6), FDA-57; R6 sanitation and maintenance record types"
screens: ["admin/record-types/:code (retention)", "assets/:id/attributes"]
components: ["RetentionAnchors relation calibration_record.asset","RetentionSlots resolver","slot-2 retention_policies items","protected attribute use_discontinued_on"]
---

# FDA-50 - Retention for equipment-adequacy records (use discontinued)

## Requirement

Records on the general adequacy of the equipment or processes (validation and evaluation documents, calibration and maintenance history that supports a decision) are kept at least 2 years after their use is discontinued. The retention engine anchors this type to a use-discontinued date: the asset's retire or disposal date, or the date a procedure or plan revision is superseded. Acceptance (F2): retiring a food-contact asset sets the retain-until date for its adequacy records; no purge before it. Priority: Must (Pack-1). Source: 21 CFR 117.315(b) (citation only); AST-15. Open: Q11. The superseded-revision anchor is deferred (PD30).

## Grounding

- Anchors `asset.retired`, `asset.disposed`, `asset.attribute:<code>`, `pack_record.field:<code>` exist; `asset.use_discontinued` is registered unavailable; relations are `pack_record.asset`, `work_order.asset`, `inspection_record.asset`, `inspection_instance.asset`; no relation for calibration (`Retention/RetentionAnchors.cs:18-60`, re-read). A `later_of` anchor is not accepted from pack data (`RetentionPoliciesPackHandler.cs` comment, re-read).
- Never `Asset.RetiredAt` as the only anchor, because a reactivation clears it (the RR22 reason).

## Design

- Add relation `calibration_record.asset` to `RetentionAnchors` (`Relations`, `IsRegisteredRelation`) and the resolver in `RetentionSlots` (verify the function; per grounding `:350-377`, not re-read).
- Slot-2 policy items per adequacy type (customer-owned list, Q11 open; shipped for calibration and the R6 sanitation and maintenance record types): one with `asset.retired`, one with `asset.disposed`, each with its relation; plus the protected date attribute `use_discontinued_on` (person-only, reason) read as `asset.attribute:use_discontinued_on`.
- A missing anchor shows "not set", never zero; a stamped date is never cleared by reactivation; how slot 1 and slot 2 combine is recorded from `RetentionService` at build (O1).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Records lens (Walter Fontaine persona): which records count as general adequacy is a customer and counsel decision, so the list is data the customer edits [SME]. Planner lens (Marcus Delacroix persona): a mothballed asset is not a retired one; the explicit date attribute lets the plant say when use really ended [SME].

## Acceptance

### FDA-50-AC1: retiring a food-contact asset stamps its adequacy records
- **Given** Cedar Valley Foods (organization Alpha, synthetic), site Plant 1 (America/Chicago), the Food pack on, instrument T-101 with two approved calibration records and the slot-2 policy on `calibration_record` (anchor asset.retired, relation calibration_record.asset)
- **When** Elena retires T-101 on 2027-06-01 and the daily pass runs
- **Then** both calibration records are stamped retain-until 2029-06-01 and no purge can happen before it; an unretired instrument's records have no slot-2 stamp ("not set")

### FDA-50-AC2: reactivation does not clear the stamp (negative)
- **Given** the stamped records of T-101 and the asset reactivated by Elena on 2027-07-01
- **When** the daily pass runs again
- **Then** the stamped date 2029-06-01 is unchanged and shown; no record becomes purgeable

### FDA-50-AC3: attribute route set by a person only
- **Given** protected attribute `use_discontinued_on` and an import batch, an automation rule and an API key
- **When** each tries to set it, then Elena sets it to 2027-05-15 with a reason
- **Then** the three non-person writes are refused (403 `protected_attribute_person_only`) with one audit row each; Elena's value is stored with her reason and stamps the linked records retain-until 2029-05-15

### FDA-50-AC4: tenant isolation with a control
- **Given** Alpha's instrument and calibration records and Nadia Cole (Administrator of organization Bravo) with an instrument whose number is also T-101
- **When** Nadia retires her T-101 and runs the pass
- **Then** only Bravo's records get stamps; Alpha's records and stamps are unchanged; control: Elena reads Alpha's stamps, 200

## Resolution (Run 15 R8)
Resolved in the Run 15 R8 commit on feature/20261129-wrenchwell-run15 (sha in dev_status R8 STOP IDLE); evidence: tests FDA50_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
