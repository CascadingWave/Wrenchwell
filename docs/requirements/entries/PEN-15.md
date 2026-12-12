---
id: PEN-15
title: "Retention floor with recorded acknowledgment"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: run9
slice: "K"
round: "R2"
status: Resolved
source: "K file row PEN-15 (K2, Must, Run 2); CG-11; F1 G2, F4 FG2, F3 CG10; SAF-68, FLT-22, REC-39; grounding K2.md PEN-15; decision PK5"
tag: PARTIAL
decisions: ["PK5", "Addendum D20 (RS)", "Addendum D28", "Addendum D33 and D34 of Run 3 (policy approval flow)", "BR D10a"]
owner-overlap: "WOM-49 and PLT-23 retention engine (amended by AM-11), PEN-13 (type registry), PEN-16 (anchors; the floor is computed per anchor), PLT-37 (pack content as data, AM-12)"
screens: ["SCR-AUD-005 Record types and retention policy form (acknowledgment dialog)", "Retention acknowledgments report (list)"]
components: []
---

# PEN-15 - Retention floor with recorded acknowledgment

## Requirement

Full source text: "**Retention floor.** Pack content can carry a **minimum retention from its source**. A shorter customer setting is allowed only with a recorded acknowledgment (who, why, when), shown on the retention screen and listed in a report. **Audit rows are kept at least as long as the longest-retained record they cover.** **Acceptance:** setting 6 months on a record type with a 1-year floor is refused until acknowledged; the acknowledgment is in the audit trail"

Row facts: priority Must; phase Run 2; source CG-11; F1 G2, F4 FG2, F3 CG10; SAF-68, FLT-22, REC-39; open question PK5 (decided: admin acknowledgment with a reason, logged, listed in a report; audit rows never go below the longest record they cover).

## Grounding

Tag: PARTIAL. REUSE: append-only policy table with a `pack_default` scope, propose and approve flow with a different approver, back-stamp event, the delete guard, the monotonic stamp trigger. NET-NEW: floor columns, acknowledgment table, the stamper rule that lets an acknowledged override replace the floor for later stamps, the audit-follows-record function and its structural test.

- `rules.retention_policy` M006 `M006_RetentionRulesConfiguration.generated.sql:134` (scope `platform_default`, `pack_default`, `org_override`; basis; `source_citation`; version; effective dates); M032 added `anchor_kind` and `anchor_event`. Append-only. No column or check uses a floor (not found by "floor", "min_retention", "source_floor").
- Proposal flow: `Wrenchwell.Modules.Retention/RetentionService.cs:150` `ProposeAsync` (audit `retention_policy.proposed`, line 192), `:197` `ApproveProposalAsync` (different approver; `retention_policy.approved` line 220; `records.retentionpolicy.updated` with old and new line 225); back-stamp `records.retentionpolicy.backstamped` line 239.
- The only "never shorten" check: `RetentionService.cs:184` compares a proposal with the previous policy; the stamper takes the longest applicable policy across scopes (`LongestApplicableAsync`, line 55).
- Stamp can never fall: `rules.tg_retention_stamp_monotonic` (`M006_RetentionRulesConfiguration.controls.sql:3`, error WW002).
- Audit events are a record type with `purge: false` (`system-seed.json:132`); no purge or partition drop was found in Modules.Audit (UNVERIFIED for the Tools partition command; the structural test below settles it).

SAF findings (both): SAF-15a the acceptance ("6 months on a 1-year floor is refused until acknowledged") contradicts "longest applicable policy wins": today a shorter org policy would silently shorten nothing, so the customer can never retain less. An acknowledged org policy must replace the floor in the stamper (`LongestApplicableAsync` ordering changes). SAF-15b the monotonic trigger refuses any decrease of `retain_until`, so an acknowledged shortening cannot lower stamps already written; it applies to records stamped after it. Addendum D20 keeps the trigger, so this entry builds exactly that.

## Design

- Additive columns on `rules.retention_policy` (pack_default rows only; both or neither; CHECK ties them to scope `pack_default`): `source_floor_value int` and `source_floor_unit text` (day, month, year). The floor sits on the pack's policy row, so a pack content version carries it with its citation.
- New tenant table `rules.retention_acknowledgment` (conventions pattern, no DELETE grant, append-only): org_id, id, policy_id (the org_override row), floor_policy_id (the pack_default row), record_type_id, floor_value, floor_unit, set_value, set_unit, reason (10 to 1000 characters), acknowledged_by, acknowledged_at, effective_from (set at approval, the first day the override governs new stamps). Unique (org_id, policy_id).
- Rule in `ProposeAsync`: for an org_override, compute the floor in force for the type on the proposal date; if `RetentionStamper.RetainUntil(today, set)` is earlier than the floor's, refuse with 422 `retention_below_floor` unless the request carries an acknowledgment reason; with it, store the acknowledgment row in the same transaction. The existing second-person approval still applies (D20, PK5: the acknowledgment is recorded, no new approver type).
- Rule in the stamper: when choosing the longest applicable policy, a floor policy that an in-force acknowledged org_override replaces is left out of the set. A platform default that is longer still wins (stated on the screen). Only stamps written on or after `effective_from` use the new choice. Existing stamps and the back-stamp pass never lower `retain_until` (trigger kept, RS).
- Audit rows follow the longest covered record: a SQL function `rules.audit_covered_until(org_id, entity_id)` returns the latest `retain_until` of the entity's stamps and of the stamps of records that follow it (null when unstamped, read as "keep"). Any code that deletes or drops audit data must call it. Structural test: `audit_event` stays `purge: false`, creating a purge policy for it is refused (`RetentionService.cs:440` text "cannot be purged"), and no source file outside the function's callers contains `DROP TABLE audit`, `DETACH PARTITION` or `DELETE FROM audit.audit_event`.
- Endpoints: existing propose route (records area, same verb as built) gains an optional `acknowledgment {reason}`; `GET /records/retention/acknowledgments` (records.view; filters record type, date range; also reachable through the existing export of lists).
- Audit events (same transaction): `records.retentionfloor.acknowledged` (floor, set value, reason id, actor, time); the existing `records.retentionpolicy.updated` carries the acknowledgment id.
- Retention record type: `retention_acknowledgment` (module records, event created, purge false, follows nothing).
- Screens: acknowledgment dialog on the policy form and a banner "Shorter than the source floor, acknowledged by (name) on (date)" on SCR-AUD-005; a read-only report list (existing list pattern) of acknowledgments.
- RS items: retention (never lowers a stamp), audit, roles (separate approver unchanged), export (the report is exported like any list).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.
- Walter Fontaine [SME]: the floor is the source's number; going under it is the customer's decision and the record must show who made it and why, not hide it.
- Priya Nair [SME]: a shorter setting that quietly rewrites old stamps would be a data-loss path; it must only reach new records.

## Acceptance

### PEN-15-AC1: shorter than the floor is refused until acknowledged
- **Given** Alpha's type `test_pack_corrective_action` with a pack_default policy of 1 year, floor 1 year, citation "Test source 4.2(b)", and administrator A on 2027-02-01
- **When** A proposes an org_override of 6 months without an acknowledgment, then again with the reason "Records are also kept in the customer's archive system"
- **Then** the first is 422 `retention_below_floor` ("This is shorter than the 1 year the source requires. Record why before saving a shorter period."), nothing is stored; the second stores the proposal and an acknowledgment row (who A, why, 2027-02-01) and the policy stays pending until a different administrator approves it

### PEN-15-AC2: the shorter setting reaches only later stamps
- **Given** record R1 closed and stamped 2027-01-05 (retain_until 2028-01-05) and an override of 6 months approved by administrator B on 2027-03-01
- **When** record R2 is closed on 2027-03-10, the back-stamp pass runs, and a direct SQL update tries to set R1's retain_until to 2027-07-05
- **Then** R2 is stamped to 2027-09-10, R1 stays 2028-01-05, and the update fails with WW002 "retain_until cannot be shortened"

### PEN-15-AC3: equal or longer needs no acknowledgment
- **Given** the same type
- **When** A proposes an org_override of 18 months
- **Then** it is accepted without an acknowledgment, no acknowledgment row exists, and the stamper keeps using the longest applicable policy (18 months)

### PEN-15-AC4: acknowledgment in the audit trail, the screen and the report
- **Given** the acknowledgment of AC1 approved on 2027-03-01
- **When** an administrator opens SCR-AUD-005 and the acknowledgments report for 2027-03-01 to 2027-03-31
- **Then** the type shows "Shorter than the source floor, acknowledged by A on 2027-02-01", the report lists one row with floor 1 year, set 6 months and the reason, and a `records.retentionfloor.acknowledged` row exists written in the same transaction as the proposal (with the audit writer forced to fail, neither the proposal nor the acknowledgment is stored)

### PEN-15-AC5: tenant isolation with negative control
- **Given** Alpha's acknowledgment and an administrator of organization Bravo with the same pack on
- **When** Bravo lists acknowledgments and requests Alpha's acknowledgment id, and then saves its own 6-month override with its own acknowledgment
- **Then** Bravo sees only its own rows, Alpha's id answers 404 (same body as an unknown id), and Alpha's stamps are unchanged; the negative controls read Bravo's own acknowledgment (200) and insert one as the owner context

### PEN-15-AC6: audit rows follow the longest covered record
- **Given** a record stamped to 2030-01-31 and its audit rows, and the structural scan of the source tree
- **When** `rules.audit_covered_until` is called for the record, a purge policy is proposed for `audit_event`, and the scan runs
- **Then** the function returns 2030-01-31 or later, the purge policy is refused ("record type audit_event cannot be purged"), and the scan finds no audit delete or partition drop outside the function's callers (the test fails if one appears)

### PEN-15-AC7: double submit (concurrency)
- **Given** the proposal of AC1 submitted twice with the same acknowledgment in two browser tabs
- **When** both reach the server within the same second
- **Then** one proposal and one acknowledgment row exist, the second request gets 409, and the proposer cannot approve their own proposal (the existing refusal)

## Deferred

The audit purge itself is not built: audit stays kept forever (`purge: false`); this entry provides the function and the tests so a later purge cannot undercut a covered record.

## Resolution (Run 9 R2)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests 024c545 (QA, before the code) and e0b5d4c (attribute list); code 677f34a (M089-M094, pack records, record signature, levels, retention floor and anchors, attributes and zone corrections, pack transaction types), 63b70ef (test repairs at their cause, K579), e0b5d4c (screens), the close-out commit after it (attribute list, sweep link).
- Suites: unit 2211/2211; structural full 1213/1214 then the one red (route sweep link) fixed and 90/90 re-run; integration Run9 408/408, broad slice (retention, records, signatures, closeout, addenda, export, inventory, stock, site schedule, assets, isolation, identity, grants, provisioning) 2186/2187 (R9-F1 pre-existing, order-dependent); frontend unit 1842/1842; E2E run9-r2 4/4 three times (first pass 4/4 after the spec and attribute-list fixes), @phone pass, run9-r1 3/3, route sweep 2/2, chains records-r2, assets-r4, run5-r1 21/21; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
