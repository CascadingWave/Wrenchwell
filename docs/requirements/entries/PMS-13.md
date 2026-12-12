---
id: PMS-13
title: "Change control for PM schedules"
module: "Preventive maintenance (PMS)"
priority: Should
phase: run4
slice: S3
status: Closed
source: "Runs/Run4/work/grounding_B1.md section 2 row PMS-13 and Q14; Addendum Run 4 D6, D24, D25"
parent: "PMS-13 (Module B). Round R2. Built with PMS-01 because Must rows PMS-01 and PMS-03 depend on it (D6)."
decisions: ["Addendum D6", "Addendum D24", "Addendum D25", "D12 simple signature"]
owner-overlap: "PMS-01 protected attributes, PMS-03 hard maximum, PMS-09 class-wide edits, PMS-14 retire, PMS-18 import (R4), WOM change notice on open orders"
screens: ["scr-pm-change-review", "scr-pm-detail"]
components: []
---

# PMS-13 - Change control

## Requirement

Full source text: "Change control: edits apply to future work orders; open ones receive a change notice; regulated PMs are versioned and need approval to change. The approval also covers CSV imports (PMS-18), class-wide edits (PMS-09) and bulk edits that touch the regulated flag, hard maximum, source or effective date (PR03 3.5). Each change keeps the old version with its effective date."

Screens: scr-pm-change-review (approve or reject a protected-attribute proposal, compare versions), scr-pm-detail (version history). Permission area: scheduling (scheduling.edit to propose, scheduling.approve to decide). RS (roles, audit).

REUSE: audit writer, `ww-status-tracker` for the proposal progress, `row_version` handling, INotifier for the approver notice (R3 digest). NET-NEW: `pm_schedule_version` (snapshot, effective date, approved_by, approved_at), `change_proposal` with the state table below, the approval gate for protected attributes (regulated flag, hard maximum, interval of a regulated PM, citation, effective date, procedure revision, retire), a version compare view, change notices on open orders.

State table, change proposal (Proposed > Approved | Rejected | Withdrawn): Proposed created by scheduling.edit with a reason; Approved or Rejected by a different person holding scheduling.approve at the PM's site (guard: approver is not the proposer; separation of duties checked on the real person, delegations as in Run 3); Withdrawn by the proposer. Events: `scheduling.pmschedule.version_proposed`, `.version_approved`, `.version_rejected`. An approved change takes effect from its effective date; the old version stays in force until then and stays viewable.

Decision (D6): non-regulated PMs edit directly with an audit event `scheduling.pmschedule.edited` (before and after); their edits apply to future orders and open orders receive a change notice, not a rewrite. Regulated protected attributes change only through a proposal. The system actor and the AI never approve.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Walter Fontaine [SME]: old versions stay viewable with effective dates; an editor cannot approve their own change [V grounding_B1 PMS-13].
- Marcus Delacroix [SME]: non-regulated edits must not need an approval queue or the planner will bypass the tool [INF].
- Priya (audit lens) [SME]: every approval records who, when and the diff [INF].
- Approver identity rules beyond "a different person with scheduling.approve" are [U]; lean: Supervisor and Administrator, per site.
- Roles/audit: RS. The approval gate exists in R2 although the row is Should, because PMS-01 and PMS-03 (Must) require it (D6).

## Acceptance

### PMS-13-AC1: Non-regulated edit applies to future orders only

- **Given** a non-regulated PM with one open generated order
- **When** a user with scheduling.edit changes the lead time
- **Then** the change is saved with `scheduling.pmschedule.edited` (before and after), the next generated order uses the new lead time, and the open order shows a change notice without being rewritten

### PMS-13-AC2: Regulated change waits for approval

- **Given** an Active regulated PM and an editor with scheduling.edit
- **When** the editor proposes a longer hard maximum with a reason
- **Then** `scheduling.pmschedule.version_proposed` is audited, the old version stays in force, the proposal shows Proposed on scr-pm-change-review, and nothing changes on generation

### PMS-13-AC3: Editor cannot approve own change (negative)

- **Given** the proposal from AC2
- **When** the same editor, even holding scheduling.approve, tries to approve
- **Then** the approval is refused with the reason "approver must be a different person", the state stays Proposed, and the refusal is audited

### PMS-13-AC4: Approval versions and keeps the old

- **Given** the proposal and a Supervisor with scheduling.approve at the site
- **When** the Supervisor approves with an effective date next Monday
- **Then** `scheduling.pmschedule.version_approved` is audited, version 2 becomes effective on that date in the site zone, version 1 stays viewable with its effective dates, and open orders keep their snapshot

### PMS-13-AC5: Reject and withdraw

- **Given** a Proposed change
- **When** the approver rejects it with a reason, and in another case the proposer withdraws
- **Then** the states are Rejected and Withdrawn with `scheduling.pmschedule.version_rejected` audited for the first, the PM is unchanged, and a rejected proposal cannot be re-approved (a new proposal is needed)

### PMS-13-AC6: Bulk and class-wide edits go through the gate

- **Given** a class-wide edit (PMS-09) touching the regulated flag of 40 instances
- **When** it is submitted
- **Then** one proposal is created for the PM definition (not 40), nothing applies until approved, and for a CSV row (PMS-18, R4) the same proposal path is used with actor type import

### PMS-13-AC7: Permission and isolation (negative)

- **Given** a user with scheduling.edit but not scheduling.approve, a user at another site, and a user of organization B
- **When** each tries to approve or open the proposal
- **Then** the first gets 403, the other two get 404, and the proposal is unchanged

## Out of scope here

CSV import (PMS-18, R4); the approver digest (R3); second approver for loosening settings (F114, deferred).

## Open questions

- Approver roles per site (lean Supervisor and Administrator).
- Whether a retire of a non-regulated PM also needs approval (lean no).

## Test notes

backend: state table, separation of duties, version effective-date switch, isolation class with negative control. e2e: propose, approve as a second user on scr-pm-change-review.

## Progress note (Run 4 R2)

- Built in R2 (commits 49fcf81, 2106713 and the R2b commit): AC1-AC5 and AC7 built and tested (pm_change_proposal state table, a different approver, versions kept; scr-pm-change-review).
- Remaining: AC6 bulk path arrives with CSV import (PMS-18, R4); the change notice to open orders arrives with the R3 notices (PLN-10). The entry stays Open until then (fork K31).

## Progress note (Run 4 R3)

- R3 changes nothing here. Remaining: AC6 bulk path with CSV import (PMS-18, R4) and the change notice to open orders. Stays Open.

## Resolution (Run 4)

- Evidence: Run 4 round R4 (R4a backend, R4c gaps, R4b frontend; the R4 commit) on branch feature/20261104-wrenchwell-run4. R2 built AC1-AC5, AC7; R4 adds AC6 (CSV import rows touching a protected attribute become one pm_change_proposal per PM with actor kind import, reported pending approval) and the change notice to assignees of open generated orders (K55). Tests: PmPartsAndImportTests PMS18_AC3 / PMS13_AC6, PmLeftoverTests K55.
- Disposition: resolved, verified by automated tests (unit, integration, E2E on the Developer stack); not yet live-verified in an orchestrator walk (Gate 5).

## Gate 4 hardening (Run 4)

- Evidence: Gate 4 commits 43bcc15 (Compliance/Security fixes, M057) and 5d72177 (self-close review fixes) on branch feature/20261104-wrenchwell-run4. G4-A1 and CR-4 (K164): a regulated draft may not be activated by anyone who changed any attribute on the draft except name, description and estimated hours. The rule fails closed (CR-12, CR-16) and compares resolved values (CR-17). pm_schedule.protected_editors (M057) is append-only and answers 403 pm_separation_of_duties. Tests: Gate4Stream1Tests G4A1_*, Gate4SelfReviewTests CR4_*/CR12_*/CR16_*/CR17_GivenRename*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the Gate 4 head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 1 (Run 4)

- Evidence: Review fix round 1 commits fa29172 and 49833e5 on branch feature/20261104-wrenchwell-run4. F9: deciding a PM change proposal (approve or reject) needs the approve verb at every site of the PM and of the proposed snapshot, including import-made proposals (403 pm_approve_site_scope). Tests: ReviewFix1SitesTests F9_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).

## Review fix round 2 (Run 4)

- Evidence: Review fix round 2 commit (see the round 2 STOP IDLE) on branch feature/20261104-wrenchwell-run4. G3/G4 (K176): the proposal-site check applies to approve only, so a reject keeps the all-target-sites check; an unresolvable snapshot entry fails closed (403 pm_approve_site_scope). Tests: ReviewFix2SitesTests G3_*/G4_*.
- Disposition: resolved, verified by automated tests (red-first plus sibling, full regression at the round head); not yet live-verified in an orchestrator walk (Gate 5).
