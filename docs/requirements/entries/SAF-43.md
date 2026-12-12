---
id: SAF-43
title: "Outside personnel (procedure exchange record)"
module: "Pack A Safety (SAF, Module F1)"
priority: Should
phase: run12
slice: "F1"
round: "R5"
status: Resolved
source: "Business_Requirements/cmms-business-requirements-F1-safety-pack.md row SAF-43 (Should, Pack-2; REG 1910.147(f)(2)(i) to (ii); 1910.146(c)(8), (c)(9); CORE WOM-35; CORE GAP G11); grounding G5.md"
tag: PARTIAL
decisions: ["Addendum S16", "S5", "S22", "S23", "S27", "SFD5"]
owner-overlap: "WOM-35 (outside vendor work, not built; G11), PEN-25 (sign-only accounts), PEN-33 (external read accounts), SAF-60 (confined space host and contractor, R4), SAF-68 (retention)"
screens: ["Procedure exchange form and detail (records/lockout/exchange)"]
components: []
---

# SAF-43 - Outside personnel (procedure exchange record)

## Requirement

Full source text (verbatim, F1 file row SAF-43):

> **Outside personnel.** A work order assigned to a contractor (WOM-35) can carry a **procedure exchange record**: the on-site employer informed the contractor of its procedures, the contractor informed the on-site employer of its procedures, who acknowledged, and the date. The record also fits the confined-space host and contractor exchange. Extension point: WOM-35 (Could in core; **CORE GAP G11**).

Priority: Should (Pack-2). Open question in F1: none.

## Grounding

Tag: PARTIAL. REUSE: sign-only external persons, a pack record for the exchange, the link table. NET-NEW: the contractor assignment on a work order (WOM-35 absent), so the pack carries its own entry.

- Sign-only accounts: `app.external_account kind sign_only` bound to a record type and slot with an expiry (`M095:234-285`; `Wrenchwell.Modules.Identity/ExternalAccounts.cs`; `SigningR3Endpoints.cs:116-128`; created with `Users.Administer`). External read accounts (PEN-33) cannot be assigned a slot (`RecordSigning.cs:515-516`).
- Work order assignment is user or team only: `ck_work_order_assignment_assignee CHECK (num_nonnulls(assignee_user_id, assignee_team_id) = 1)` (`M036_AssignmentApproval.sql:70`); no vendor column (`app.vendor` is M062). A contractor appears only on `inspection` rows (`performed_by_kind 'contractor'`, `M051:176,225`) and `work_order_other_cost` (`WorkOrders.cs:30`).
- WOM-35 and G11 are not closed (AM-20 wording only; no WOM-35 entry file).
- AM-20 states the rule: PEN-33 accounts and no anonymous links.

SAF findings: (1) F1 "A work order assigned to a contractor (WOM-35)": no such assignment exists, so the record links to any work order the on-site employer chooses (kind `work_order` in `pack_record_link`) and names the contractor in its own fields; (2) WOM-35 says "shared by link or limited access"; the product rule is sign-only accounts and no anonymous links.

## Design

- Record type `procedure_exchange` (manifest `record_types`, S1): regulated true, statuses `open` and `acknowledged` (closing), `exchange_kind` choice `lockout` or `confined_space`. `fields` (set once): `contractor_company` (text 2 to 120), `contractor_contact` (text), `employer_informed_contractor` bool, `contractor_informed_employer` bool, `exchange_date` (date, site-local), `procedures_covered` (text, 3 to 500; names the procedure titles, never procedure text). Anchored on the asset (`pack_record.asset_id`) and linked to a work order by `pack_record_link` (`work_order`; at most one).
- Slots (manifest `signature_slot_rules`): slot 1 single "on-site employer informed", signer holds `pack_records.sign`; slot 2 single "contractor acknowledged", signed through a PEN-25 sign-only account bound to `procedure_exchange` and slot 2 with an expiry. Both `required` true; close guard `slots_signed [1,2]` (spec section 3) so the record shows "who acknowledged and the date" before it closes; closing never touches the work order.
- Endpoints (area `pack_records`): `POST /procedure-exchanges` (create), `GET /procedure-exchanges/{id}` (view); signing through the existing routes; closing through `POST /pack-records/{id}/status`. A sign-only contractor account sees only this record slot.
- Audit: `records.procedureexchange.opened` plus existing `records.packsignature.signed`, `records.slot.completed`, `records.packrecord.closed`.
- Retention: record type `procedure_exchange` (default per SAF-68 in R6; source "none stated"). Person-only (S27). Protected attributes: none.
- Thin screen: one form and detail page on the existing pack record patterns; the contractor uses the existing sign-only page.
- RS: external accounts (sign-only scope, expiry), signatures, isolation, audit, retention, roles.

## SME lens notes

- Walter Fontaine [SME]: the exchange runs both ways, and the contractor must be able to show their acknowledgment without an employee account.
- Priya Nair [SME]: a sign-only account for one slot and one record type, with an expiry, is the smallest outside access; no open link.

## Acceptance

### SAF-43-AC1: exchange recorded both ways

- **Given** WO-1060 at Plant 1 for contractor "Delta Electric LLC", asset Stamping Press 4, Dev Patel (Safety Coordinator, `pack_records.sign`) and a sign-only account for contact Sam Reyes bound to slot 2, expiring 2027-03-12
- **When** Dev creates the exchange with both bool fields true, `exchange_date` 2027-03-08, `procedures_covered` "LOTO-PRESS-04 rev 3; Delta lockout card", signs slot 1, and Sam signs slot 2 on 2027-03-08 at 09:05 local
- **Then** the record shows both signatures with names and times, then closes with `records.packrecord.closed`, and WO-1060 status is unchanged

### SAF-43-AC2: contractor must come through a sign-only account (negative)

- **Given** a PEN-33 external read account for Sam Reyes
- **When** Sam tries to sign slot 2
- **Then** 403 with the existing refusal for read accounts ("You are not expected to sign this slot.") and no signature row exists

### SAF-43-AC3: close needs both acknowledgments (negative)

- **Given** only slot 1 signed
- **When** Dev sets the status to acknowledged
- **Then** 409 `close_requirements_open` ("Slot 2 (contractor acknowledged) is not signed.") and the record stays `open`

### SAF-43-AC4: expired sign-only account

- **Given** the account expired 2027-03-12 and today is 2027-03-13
- **When** Sam signs
- **Then** the sign-in is refused by the existing expiry rule and no signature or audit row is written

### SAF-43-AC5: tenant and site isolation with negative control

- **Given** the exchange at Plant 1, a Bravo administrator and an Alpha user at Plant 2
- **When** each calls `GET /procedure-exchanges/{id}` and `POST /procedure-exchanges` naming WO-1060
- **Then** both get 404 (same body as an unknown id); negative control NC1: Dev reads it (200); NC2: Dev creates an exchange on WO-1061 (201)

### SAF-43-AC6: audit and idempotent create

- **Given** a create with `X-Client-Operation-Id` 0192f0aa-4300-7000-8000-000000000001 sent twice, and a forced audit failure case
- **When** the requests run
- **Then** one record and one `records.procedureexchange.opened` row exist (the repeat returns the same record); in the failing case no record exists

## Deferred

- WOM-35 (a work order assigned to a contractor) and G11 stay open in core; the pack links to any work order and names the contractor in fields. Owner: a later run that builds WOM-35. The vendor master (`app.vendor`) link is not used.

## Resolution (Run 12 R5)

- Evidence (commits on feature/20261116-wrenchwell-run12): review fix clusters E 7e2b048e and F 3cd4396a before R5; red tests by the QA Engineer subagent before the code 252bd748; code 55d90d44 (lockout record and procedure exchange services, data-driven close requirements, sweeps, escalation of pack records, R3 alignment, F836), 3b7194e0 (structural fixes), b4202a91 (screens); E2E de46b799; R5b defect fixes red-first 8c677edd then 8b05e6b8 (record-scoped people read F868, phone-width layout, close items by step name, review queue record label). No migration.
- Suites: unit 2603 (LockoutRulesTests 55/55); integration whole INT/Run12 786/787 at the R5 build then SAF43_AC2 expected text amended (F852) 10/10, R5bFixTests 10/10, Run12.R5* 122/122, siblings 370/370 and Run9 review 68/68; structural sweep green (Run12RoundR5Tests 30/30, LockoutRoutesCarryNotice 5/5, Run9 R6/R7 149/149 after F853); frontend 2274/2274; E2E run12-r5 3/3 + slowmo with 0 unexpected failed requests, rerun after R5b with no workarounds green (plain clicks at 320 px, handover through the screen), regressions run12-r1..r4, run3-r4b, route sweep green on the Developer stack.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. The orchestrator closes after merge.
- A read account is refused by the route permission filter with the generic 403 before the slot check (F852); no signature is written.
