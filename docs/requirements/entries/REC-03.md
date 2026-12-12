---
id: REC-03
title: "Part 11 style record types, set by the customer"
module: "Pack D Regulated electronic records (REC)"
priority: Must
phase: run15
slice: "F3"
round: "R1"
status: Resolved
source: "F3 file row REC-03; grounding G1 (REC-03); Addendum PD1, PD5"
tag: PARTIAL
decisions: ["PD5", "PD1", "RD2", "D12", "D8", "Run 9 PEN-14"]
owner-overlap: "REC-01 (gate), REC-10 (level stored on the signature), REC-15/16 (R2 ceremony reads the level), REC-50 (R4 closed records), calibration (R6 wires calibration_record)"
screens: ["records/retention (signature level per record type, existing)", "regulated-records/settings (suggestions list)"]
components: ["CoreSignedKinds (Work.Contracts)", "PackRecordSupport.OnForOrganizationAsync", "PackRecordSignatureLevelService", "SignatureService.PolicyOfAsync(subjectType, siteId)", "manifest key signature_level_suggestions"]
---

# REC-03 - Part 11 style record types, set by the customer

## Requirement

**Part 11 style record types, set by the customer.** The customer chooses which record types use the Part 11 style signature level and which stay simple (D12). The pack ships a suggested list as content (for example inspection records, calibration records, regulated closeouts, controlled documents) and the customer confirms or changes it. A change is effective-dated, audited with who and why, and never alters records already signed. Each signature slot on a record type has a fixed meaning (REC-08). Priority: Must (Pack-1). Acceptance (F3): record type X set to Part 11 style on 1 March; a record signed on 20 February keeps its simple signature and shows its level; a record signed on 2 March uses the full ceremony.

## Grounding

Tag: PARTIAL. Re-verified on main 6bc2978c.

- Built for pack record types and certifications: resolver `Retention/PackRecordLevels.cs:25-35`, save with stricter-at-once and lower-needs-a-different-administrator and no back-dating (`:60-107`), table `app.record_type_signature_level` (`M091:9-36`), stored `level` on each signature.
- NOT built for core kinds: `OnForOrganizationAsync` accepts only a pack-coded `app.pack_record` type or the certification type (`Retention/PackRecordSupport.cs:421-433`); work-order signatures use one organization rule `signature.part11_enabled` and `PolicyAsksPart11 = true` (`Work/SignatureService.cs:566-575`); the promised closeout level map never arrived.
- The seed already has the core record types `work_order`, `work_order_step`, `inspection_record`, `document_revision`, `calibration_record` (`Data/Seed/system-seed.json:198-222,282`).

## Design

- `CoreSignedKinds` (one static map, Work.Contracts): `work_order` (subjects work_order, work_order_closeout, work_order_approval), `work_order_step`, `inspection_record` are wired; `document_revision` and `calibration_record` are offered only when their signing path calls the resolver (R9, R6). A structural test pins the wired list to the callers.
- Widen `OnForOrganizationAsync` and the level writer to these codes while `regulated_records` is on at any site of the organization (PD1: the only gate); off = the unknown-type 404.
- `SignatureService.PolicyOfAsync(subjectType, siteId)`: map the subject to a record type, read the level for the site-local date; a row or type default decides in either direction; no row and no default = the organization rule (existing tenants unchanged). Lowering still needs a different administrator.
- `signature_level_suggestions` content item is advice only; the customer confirms through the existing route (RD2).

## SME lens notes

AI persona lenses, not experts; no compliance sign-off. Records lens (Walter Fontaine persona): which records fall under Part 11 is the customer's call with counsel (F3 Q1); the product only records the choice and its date [SME]. Field lens (Rosalie Thibodeaux persona): setting a type to Part 11 must not surprise a technician mid-shift; effective dates start today or later (no back-dating).

## Acceptance

### REC-03-AC1: effective-dated level for a core kind
- **Given** Alpha with `regulated_records` on, work-order closeouts at the organization rule (simple), and Mara Quinn
- **When** Mara saves level `part11` for record type `work_order` effective 2027-03-01 with the reason "Pilot line", a closeout is signed on 2027-02-20 and another on 2027-03-02
- **Then** the first signature row stores level `simple`, the second stores `part11` and needed the password and the authenticator code, and the audit shows `records.signaturelevel.set` with Mara and the reason

### REC-03-AC2: lowering needs a different administrator; back-dating and duplicates are refused (negative controls)
- **Given** the `work_order` level `part11` in force
- **When** Mara saves `simple` effective tomorrow, then Mara tries to approve her own proposal, then saves a level effective yesterday, then saves a second row for the same date
- **Then** the lowering is stored proposed and stays `part11` until Owen Pratt approves, Mara's self-approval is refused, the back-dated save is 422, and the duplicate is 409 `LevelExists`

### REC-03-AC3: no row means today's behaviour; the pack gate for core kinds
- **Given** a work-order step kind with no level row and the organization rule `signature.part11_enabled` false, and a second organization Bravo with the pack off
- **When** a step is signed in Alpha, and Bravo's administrator Nadia Cole saves a level for `work_order`
- **Then** the Alpha step signature is `simple` exactly as before the change; Nadia's save answers the unknown-type 404 because the pack is off for Bravo and nothing is written

### REC-03-AC4: a per-type row beats the organization rule in either direction
- **Given** the organization rule on (every subject part11) and a `work_order_step` level row `simple` approved and in force
- **When** Dana Ortiz signs a checklist step and then a closeout
- **Then** the step signature is `simple` (the per-type row decides) and the closeout stays `part11` (no row for `work_order`, so the organization rule applies)

### REC-03-AC5: isolation and replay
- **Given** Alpha's `work_order` level rows and Nadia Cole of Bravo
- **When** Nadia lists levels for `work_order`, and Mara posts the same save twice with one operation id
- **Then** Nadia sees only Bravo's rows (none) and a type hidden from her answers the unknown-type 404; the replay returns the first row and writes no second row

## Resolution (Run 15 R1)
Resolved in the Run 15 R1 commit on feature/20261129-wrenchwell-run15 (see Podium-ModuleStatus.md / dev_status R1 STOP IDLE for the sha); evidence: tests REC03_* in backend/tests/*/Run15 green. Disposition: resolved, not yet live-verified (runtime validation at Gate 4).
