---
id: INV-23
title: "Requisition and approval with duty separation"
module: "Parts, inventory and purchasing (INV) - Requisitions"
priority: Must
phase: run5
slice: S4
status: Closed
resolved: 2026-11-08
source: "Business_Requirements/cmms-business-requirements-D-parts-inventory-purchasing.md INV-23; Runs/Run5/work/grounding_B.md section 1 INV-23, A9; grounding_C.md section 1c (separation of duties); Addendum Run 5 D16, D24"
parent: "INV-23 (Module D). Round R3."
decisions: ["Addendum D16", "Addendum D23", "Addendum D24", "Addendum D25", "Addendum D29", "RS2", "RS7", "A9 (grounding_B)"]
owner-overlap: "INV-20 (drafts land here), INV-22 (vendor insurance warning), INV-24 (PO from an approved requisition), INV-18 (direct purchase is a requisition kind), WOM-18 (cost), PLT approval defaults"
screens: ["scr-req-list", "scr-req-form", "scr-req-approve"]
components: ["RequisitionService", "RequisitionStateTable", "ApprovalRules (rule set purchasing.approval)", "SplitRequisitionCheck"]
---

# INV-23 - Requisition and approval

## Requirement

Full source text (Module D, controlling): "**Requisition and approval**: in its basic form (create, approve or reject, history) this is **Must**, because INV-20 drafts requisitions and INV-24 needs them; rule-based approval by amount or category and approver edits are the fuller form. **Duty separation:** the requester, approver and receiver of one purchase are different people unless an admin-set small-site exception is recorded (PR03 5.5)."

Screens: scr-req-list (filters state, requester, vendor, site; sibling-total warning chip), scr-req-form (standard or direct, lines with part or free description, vendor, site, optional work order), scr-req-approve (approve, change quantities, reject with reason). Permission area: purchasing (view, create, edit, approve, order). Approver baseline: Supervisor holds purchasing.approve. Sensitive action: purchasing.approve.

REUSE (confirmed paths): numbering `INumberingService.NextAsync` with a new kind requisition (REQ- plus 6 digits; migration M063 re-adds the `applies_to` CHECK, `baseline-config.json` numbering row, upgrade creates sequences for existing orgs; grounding_A 2.13); workflow convention and state table template `backend/src/Wrenchwell.Modules.Work.Contracts/WorkOrderStateTable.cs` and `ProjectService.cs`; `IAuditWriter` (`backend/src/Wrenchwell.Modules.Audit.Contracts/AuditContracts.cs`); rule data (`RuleLookup`) for approval thresholds; `app.tenant_configuration` for the small-site exception; separation-of-duties precedent from Runs 3 and 4 (verifier not doer; second administrator for loosening, ruling 3-11). NET-NEW: `requisition` and `requisition_line` tables (M063), state table, approval rule set `purchasing.approval`, the sibling-total check, the three screens. Grounded by search: requisition, purchase request (none on disk).

State table, requisition (Draft > Submitted > Approved | Rejected | Changed > Ordered | Cancelled): Draft to Submitted (purchasing.create, guard: lines present, vendor Active, parts Active), Submitted to Approved (purchasing.approve, guard: approver is not the requester unless the small-site exception is on and recorded), Submitted to Rejected (reason required), Submitted to Changed (approver edits quantities; reason required; goes back for approval by a person other than the requester), Approved to Ordered (PO created, INV-24), Draft or Submitted to Cancelled. Edit after Approved returns the requisition to Submitted. Events: `purchasing.requisition.created`, `.submitted`, `.approved`, `.rejected`, `.changed`, `.ordered`, `.cancelled`.

Decisions (Addendum D16): approval itself is always required; thresholds by amount and category are rule data with default NONE for amounts (scope lean 4); duty separation ON by default (RS2); small-site exception is an admin setting, audited; the split-requisition sibling check reports same requester, same vendor, within 24 hours (window is rule data, orchestrator default to confirm); an expired vendor certificate warns with a reason, per INV-22.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified. Storeroom defaults are "orchestrator default, to confirm with a practitioner".

- Gwendolyn Hebert [SME]: approval bypass has four forms: self-approve, approve then edit the amount, split orders under the threshold, and an absent approver's delegate [V grounding_B INV-23 failure modes].
- Walter Fontaine [SME]: the approver's decision and the reason are the record; nothing here is a legal control [INF].
- Raymond Guidry [SME]: the approver sees the whole requisition and the vendor warning on one screen [INF].
- Delegated or absent approver: not built; lean: any other holder of purchasing.approve may approve [U].
- Small-site exception: allows requester = approver only when an administrator turned it on and a reason is recorded on each use [SME].
- Roles, audit, retention: RS. Requisitions are retained, never purged, with no user delete action (D25, RS8).

## Acceptance

### INV-23-AC1: Create, submit and history

- **Given** a Storeroom user with purchasing.create and an Active vendor
- **When** they create a requisition with two lines and submit it
- **Then** it gets a REQ-nnnnnn number, state Submitted, `purchasing.requisition.created` and `.submitted` are audited with actor kind human, and the history tab lists each transition with who and when

### INV-23-AC2: Approve and reject

- **Given** a Submitted requisition and a Supervisor with purchasing.approve who is not the requester
- **When** the Supervisor approves, and on another requisition rejects with no reason and then with a reason
- **Then** the approval is stored with `purchasing.requisition.approved`, the reject without a reason is refused, and the reject with a reason stores it and notifies the requester in-app

### INV-23-AC3: Self-approval refused (duty separation, negative)

- **Given** a user who holds purchasing.approve and created the requisition, small-site exception off
- **When** they approve it
- **Then** the approval is refused with a stable error code, the state stays Submitted, and the refusal is audited without secrets

### INV-23-AC4: Small-site exception is recorded

- **Given** the administrator turned the exception on with a reason, and a requester who is the only approver
- **When** they approve their own requisition
- **Then** the approval is accepted, the reason and the exception flag are stored on the requisition, the setting change is audited, and the approval appears in the sibling and exception report

### INV-23-AC5: Approver changes quantities

- **Given** a Submitted requisition for 10 units
- **When** the approver changes the quantity to 6 with a reason
- **Then** the requisition becomes Changed with old and new values in `purchasing.requisition.changed`, the requester is notified, and the changed requisition can be approved only by a person other than the requester

### INV-23-AC6: Edit after approval returns to Submitted

- **Given** an Approved requisition not yet ordered
- **When** the requester changes a quantity or price on a line
- **Then** the state returns to Submitted, the earlier approval is shown as superseded in the history, and no PO can be created from it until it is approved again

### INV-23-AC7: Split-requisition sibling check

- **Given** an approval threshold of 500 USD (rule data set in the test), and a requester who submits three requisitions of 300 USD to the same vendor within 24 hours
- **When** the third is submitted
- **Then** the list and the approve screen show a sibling-total warning (900 USD across 3 requisitions), the approver must acknowledge it, the acknowledgement is audited, and requisitions by different requesters or vendors are not grouped

### INV-23-AC8: Approval rule by amount and category

- **Given** a rule that requisitions over 1,000 USD need approval by a user holding purchasing.approve at the site and no amount rule exists otherwise
- **When** a 400 USD and a 1,500 USD requisition are submitted
- **Then** both need approval (approval is always required), the amount rule is read from rule data and not from code, and with no rule set the default is no amount threshold

### INV-23-AC9: Inactive vendor, retired part and expired insurance (negative)

- **Given** an Inactive vendor, a Retired part and a vendor with an expired certificate
- **When** a user submits requisitions naming each
- **Then** the first two are refused with inline errors, and the third is accepted only with a reason (or refused when the block setting is on), per INV-22

### INV-23-AC10: Isolation, site and permission (negative)

- **Given** a user of organization B, a Planner without purchasing.approve, and a requisition at Site B read by a user limited to Site A
- **When** each requests or approves it
- **Then** the B user and the Site A user get 404 with the missing-record body, the Planner gets 403, and nothing is stored

### INV-23-AC11: Idempotent submit and approve

- **Given** a submit or approve request sent twice with the same X-Client-Operation-Id, and two approvers acting at once
- **When** the requests arrive
- **Then** one transition is recorded, the second approver gets a clear 409, and one audit event exists per transition

## Out of scope here

Delegated or absent approver routing; multi-level approval chains; PO document and receiving (INV-24); vendor invoices and three-way match (INV-25, 1.1); ERP connector (PLT-33).

## Open questions

- Whether the sibling-total window (24 hours) and the default of no amount threshold are right for a real tenant (orchestrator defaults, to confirm).
- Whether Planner should create requisitions (lean: no; Storeroom creates, Supervisor approves).

## Test notes

unit: state table transitions and guards, sibling-total grouping, threshold read from rule data. structural: state table matches the SQL CHECK, events three segments and registered, verbs in all four places, no literal threshold, no DELETE grant, migration lock entry. integration: self-approval, exception path, change then re-approve by another person, edit-after-approval, concurrent approvers, split check, cross-tenant 404, out-of-site 404, idempotent retry, isolation class with owner-context negative control. e2e (desktop): create, submit, approve with a second user, reject with reason. frontend unit: form and approve dialog validation.

## Closure

Resolved in Run 5 R3: requisition Draft > Submitted > Approved | Changed | Rejected > Ordered | Cancelled; the server computes canDecide and reasonCode (the requester cannot approve); the approver may change quantities or reject; an edit after approval returns it to Submitted; the split check warns only; line category optional (K222).

Evidence: Run 5 round R3 on branch feature/20261107-wrenchwell-run5 (R3 commit; red against e00159b, green R3 integration 173/173, structural 88/88, E2E run5-r3 on the Developer stack). Disposition: resolved, verified by automated tests; not yet live-verified in an orchestrator walk (Gate 5).
