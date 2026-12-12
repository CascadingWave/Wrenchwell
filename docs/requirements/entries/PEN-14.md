---
id: PEN-14
title: "Signature level per record type, effective-dated"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R2"
status: Resolved
source: "K file row PEN-14 (K2, Must, Run 2); CG-10; F3 CG1; REC-03, 50; grounding K2.md PEN-14"
tag: PARTIAL
decisions: ["Addendum D6", "Addendum D8 (RS)", "Addendum D9", "Addendum D28", "PK8", "BR D5"]
owner-overlap: "WOM-51 (level, auth methods), WOM-25, PEN-13 (registry), PEN-19 to PEN-21 and PEN-24, PEN-25 (R3: stored content, slots, session rule, signing non-work-order records), AM-13"
screens: ["SCR-AUD-005 Record types (signature level panel on the type detail)"]
components: []
---

# PEN-14 - Signature level per record type, effective-dated

## Requirement

Full source text: "**Signature level per record type.** Each registered record type (PEN-13) sets its own signature level (simple or Part 11 style, WOM-51), effective-dated. The closeout-level map (A9) stays the default for work orders"

Row facts: priority Must; phase Run 2; source CG-10; F3 CG1; REC-03, 50; open question: none.

## Grounding

Tag: PARTIAL. REUSE: the two levels and their auth rules (`simple`, `part11`), the `ck_signature_part11_method` rule, `SignatureService` credential checks, the effective-dating pattern of `clock_template_version` and `downtime_cost_rate`, the second-approver helper `IApprovalPolicy.EnsureSeparateApprover`. NET-NEW: a per-type, effective-dated level and the resolver that reads it.

- `app.signature` M038 `M038_SignaturesSafety.sql:43`: `level text DEFAULT 'simple' CHECK (level IN ('simple','part11'))`; `ck_signature_part11_method` line 78 (part11 needs `credential_and_second_factor`).
- Level selection today: `Wrenchwell.Modules.Work/SignatureService.cs:413` reads `rules.BoolAsync(RuleSets.WorkOrderSignature, RuleSets.SignaturePart11Enabled)`; `PolicyAsksPart11 = true` at line 416; the comment at line 406 says the level map "arrives with the closeout screens, R6".
- The seed value `{"key": "signature.part11_enabled", "bool": false}` at `Wrenchwell.Data/Seed/system-seed.json:547`, rule set `workorders.signature`.
- Level constants and policy: `Wrenchwell.Modules.Work.Contracts/SignatureContracts.cs:12` (`SignatureLevels`), `:61` (`AuthMethod`), `:73` (`SignaturePolicy.Level`).
- The closeout level A9 sits on `app.work_order_type_setting.closeout_level` (`WorkOrderSettingsService.cs:48,84,103`) and drives closeout steps only.

SAF findings (all four): SAF-14a the signature level does NOT follow the closeout level (A9): it is one organization-wide rule, so "A9 stays the default" has nothing to be the default of; the default for work orders is the org rule `signature.part11_enabled`. SAF-14b WOM-51 text says full credentials at first signing in a session and one component after; the code requires password and authenticator code at every Part 11 signing (the session rule is PEN-21, R3). SAF-14c signing is work-order-only (`app.signature.work_order_id NOT NULL`); a per-type level cannot be used on a pack record until `app.record_signature` exists (built by PEN-13 in this round). SAF-14d no signature setting is effective-dated anywhere.

## Design

- Rule for this row (reads K as the data says): the default for work orders stays the existing org rule `signature.part11_enabled` (this corrects "A9" in the K text; wording only). A per-type level row, when present, wins for that record type from its effective date.
- New tenant table `app.record_type_signature_level` (conventions pattern: composite PK, UUIDv7, FORCE RLS, no DELETE grant, `tg_bump_row_version`, `tg_reject_delete`, `tg_reject_truncate`, `tg_immutable_keys`): org_id, id, record_type_id (FK to `rules.record_type`), level (simple or part11), effective_from date, reason, proposed_by, proposed_at, approved_by, approved_at. Unique (org_id, record_type_id, effective_from). A row is in force when `approved_at` is set. One state transition only: `approved_by` and `approved_at` from null to a value (trigger, WW001 otherwise).
- Pack default: a nullable `signature_level` column on `rules.record_type` (added by PEN-13), copied into a tenant row (approved, effective at the pack switch-on date) when the pack is switched on (D1).
- Resolver `IRecordTypeSignatureLevel.LevelAsync(orgId, recordTypeCode, onDate)` in `Retention.Contracts`, implemented in the Retention module; `SignatureService.PolicyOfAsync` and the new pack record signing call it. Order: latest approved tenant row with `effective_from <= onDate`, else the type column, else (work orders and every type with no row) the existing org rule. `onDate` is the signing instant as a date in the record's site time zone.
- Rules: raising to a stricter level (simple to part11) applies as soon as it is saved. Lowering (part11 to simple) is stored unapproved and takes effect only after a different administrator approves it (D84 pattern, fixed rule, RS conservative ruling). `effective_from` must be on or after the day of approval; no backdating. A signature stores the level it was made at; later changes never touch signed records.
- The strict ceremony (password and second factor at every Part 11 signing) stays the default (D8, RS). The relaxed session rule is a per-type setting of PEN-21 in R3 and is not built here.
- Endpoints: `GET /records/record-types/{code}/signature-levels` (records.view), `POST /records/record-types/{code}/signature-levels` (records.administer; body level, effectiveFrom, reason), `POST /records/record-types/{code}/signature-levels/{id}/approve` (records.administer; a different person).
- Audit events (same transaction, constants in `PackRecordEvents`, listed in the event catalog): `records.signaturelevel.set` (a raise, old and new level), `records.signaturelevel.proposed` (a lowering), `records.signaturelevel.approved`.
- Retention record type: `record_type_signature_level` registered, module records, event created, purge false.
- Screens: a "Signature level" panel on the existing record type detail (SCR-AUD-005): table of levels with effective dates, a Raise or Propose lowering form, an Approve action for another administrator.
- RS items: signatures (level never silently lowered), audit, roles (separate approver).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: a level change must have a date an auditor can read next to each signature, so each signature keeps the level it was made at.
- Priya Nair [SME]: lowering a signature level is the dangerous direction and needs a second person; raising can be immediate.

## Acceptance

### PEN-14-AC1: level changes on its effective date
- **Given** Alpha's type `test_pack_corrective_action` at level simple, and an administrator who on 2027-03-20 saves level part11 effective 2027-04-01 (America/Chicago site Plant 1)
- **When** a user signs record "CA-0001" on 2027-03-31 at 23:30 local and another user signs "CA-0002" on 2027-04-01 at 00:30 local
- **Then** the first `record_signature` has level simple, the second has level part11 with auth_method `credential_and_second_factor`, and a `records.signaturelevel.set` row holds old simple and new part11

### PEN-14-AC2: Part 11 level refuses a weak ceremony (negative)
- **Given** the type at part11 from 2027-04-01 and a user with a correct password
- **When** the user signs "CA-0003" with the password only
- **Then** the answer is 403 with "A Part 11 style signature needs your password and an authenticator code." (code `signature_credentials_required`), no `record_signature` row is stored, and no `records.packsignature.signed` row is written

### PEN-14-AC3: lowering needs a second administrator
- **Given** administrator A who on 2027-05-10 proposes level simple effective 2027-05-15
- **When** A approves the row, then administrator B approves it on 2027-05-12, and later a different proposal is approved on 2027-05-16 for effective date 2027-05-15
- **Then** A gets 403 "You proposed this change; another administrator must approve it."; B's approval puts it in force from 2027-05-15 and the level on 2027-05-14 is still part11; the late approval is 422 `effective_date_passed` ("The effective date has passed. Propose the change again."); rows `records.signaturelevel.proposed` and `.approved` exist with the two different actors

### PEN-14-AC4: work orders and past signatures are unchanged
- **Given** a work order type with no level row and the org rule `signature.part11_enabled` false, then set true by the existing rule path, and a pack signature made at simple on 2027-03-31
- **When** a work order is signed before and after the rule change, and the type level is raised on 2027-04-01
- **Then** the work order signature is simple, then part11, exactly as before this entry; the pack signature of 2027-03-31 still says simple

### PEN-14-AC5: tenant isolation with negative control
- **Given** Alpha's level rows and an administrator of organization Bravo that has the same pack switched on
- **When** Bravo reads `GET /records/record-types/test_pack_corrective_action/signature-levels` and approves Alpha's row id
- **Then** the list shows only Bravo's rows and the approve call answers 404 (same body as an unknown id); the negative controls read Bravo's own rows (200) and write one as the owner context

### PEN-14-AC6: audit in the same transaction and a double save (concurrency)
- **Given** two administrators who both save level part11 for effective date 2027-06-01 at the same moment
- **When** both requests commit
- **Then** one succeeds and the other gets 409 `signature_level_exists`; one `records.signaturelevel.set` row exists; with the audit writer forced to fail, no level row is stored

## Deferred

The relaxed session rule per record type and the stored signed content are R3 (PEN-19, PEN-21). Signing of pack records beyond the minimal path of PEN-13 (slots, sign-only accounts) is PEN-20 and PEN-25 (R3).

## Resolution (Run 9 R2)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 024c545 (QA, before the code) and e0b5d4c (attribute list); code 677f34a (M089-M094, pack records, record signature, levels, retention floor and anchors, attributes and zone corrections, pack transaction types), 63b70ef (test repairs at their cause, K579), e0b5d4c (screens), the close-out commit after it (attribute list, sweep link).
- Suites: unit 2211/2211; structural full 1213/1214 then the one red (route sweep link) fixed and 90/90 re-run; integration Run9 408/408, broad slice (retention, records, signatures, closeout, addenda, export, inventory, stock, site schedule, assets, isolation, identity, grants, provisioning) 2186/2187 (R9-F1 pre-existing, order-dependent); frontend unit 1842/1842; E2E run9-r2 4/4 three times (first pass 4/4 after the spec and attribute-list fixes), @phone pass, run9-r1 3/3, route sweep 2/2, chains records-r2, assets-r4, run5-r1 21/21; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
