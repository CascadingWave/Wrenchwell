---
id: PEN-31
title: "Operator role scope (permission matrix hook)"
module: "Pack enablement (PEN, Module K)"
priority: Must
phase: "run3, run9"
slice: "S2 hook; K"
round: "R4 (Run 9 amendment)"
tag: REUSE
status: Resolved
resolution: "R5 (R5a code 0d5f323; R5b tests fadf3ad; R5b code and R5 close commit); full suite 3465/3465 (unit 1289, structural 161, integration 2015 incl. Run3 1097), frontend 710/710, E2E 144 on a fresh database (run3-r5a and run3-r5b green), 0 failed requests on 27 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md (Module K hooks); Module K PEN-31 (1a-S); decision PK10 (accepted); CG-25; Addendum v1 D12, D17; R-15"
parent: "PEN-31 (Module K). A wording change plus permission matrix and tests; still to be confirmed with a practitioner."
decisions: ["Addendum D12", "Addendum D17", "PK10", "R-15"]
owner-overlap: "WOM-41 baseline roles, WRQ-01 requester submit, comments visibility, PLT-53 operator badge sign-in (Run 1)"
screens: ["scr-wrq-staff-add", "scr-wom-list"]
components: []
---

# PEN-31 - Operator role scope (permission matrix hook)

## Requirement

Full source text: "**Operator role scope.** The Operator role (WOM-41, PLT-53) can: submit requests, complete operator-level checks and driver vehicle inspection reports, **see** the out-of-service or hold status of the assets it runs, and acknowledge a review of a hold. It cannot execute work orders or see costs"

Run 3 cheap form: the Operator/Driver role already exists (Run 1, PLT-53, badge sign-in "inspect and report functions") [V grounding_A section 4]. This row adds the Operator column to the S2 permission matrix and tests: Operator has requests create and view own, reads requester-visible comments, and sees the status badge of the assets it runs; it lacks work order execute, time, completion and every cost or rate field (omitted from API responses, not just hidden). Hold status and DVIR belong to later runs (hold records, Fleet pack); out-of-service visibility arrives with WOM-47. Screens: scr-wrq-staff-add (submit) and scr-wom-list (limited view). Permission areas: requests, work_orders, comments. RS: roles.

REUSE: the Operator and Driver baseline role and `IsOperatorDriver` on `app.app_user`; badge sign-in; `.Requires` metadata. NET-NEW: matrix rows and tests. Decision: least privilege until confirmed with a practitioner; the role's permission list cannot select administer or export (already true, Identity spec).

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: omit cost fields from responses and test the omission, not only the screen [V grounding_B2].
- Terrence Boudreaux [SME]: an operator needs to see that an asset is out of service before using it; available once WOM-47 lands [INF].
- Rosalie Thibodeaux [SME]: the operator on a shared station signs in by badge; the matrix applies to that session unchanged [INF].
- The exact scope is [U]: to be confirmed with a practitioner (PK10).

## Acceptance

### PEN-31-AC1: Operator submits and sees own requests

- **Given** a badge-signed Operator at their site
- **When** they submit a request for an asset at that site
- **Then** it is accepted, appears in their own list only, and `requests.request.submitted` is audited with the operator as actor

### PEN-31-AC2: Operator cannot execute (negative)

- **Given** an Operator
- **When** they call the start, time-log, completion and any cost or rate endpoint for a work order
- **Then** each returns 403, no state changes, and no cost or rate field appears in any response body

### PEN-31-AC3: Visible comments only

- **Given** a request with one internal and one requester-visible comment
- **When** the Operator who submitted it opens it
- **Then** only the visible comment is returned; the internal one is absent from the response

### PEN-31-AC4: Role cannot gain administer or export

- **Given** an administrator editing the Operator role
- **When** they try to add administer or export
- **Then** the grant is refused with the reason stated

### PEN-31-AC5: Phone and tenant isolation

- **Given** an Operator on a 320 px phone and a user of organization B
- **When** the Operator opens their list and B requests an A request id
- **Then** the list fits the screen and shows only the Operator's own requests, and B gets 404

## Out of scope here

Hold status and acknowledgement of a hold review (hold records, later); DVIR (Fleet pack); confirming the scope with a practitioner.

## Open questions

- Scope confirmation with a practitioner remains owed (PK10).

## Test notes

backend/api: permission-matrix test for the Operator across every S2 endpoint; response-shape test for omitted cost fields. e2e: Operator submit, @phone.

## Run 9 amendment

Reopened by Run 9 round R4 (Addendum D14, D17, D26; source Module K PEN-31, AM-10; grounding K4 PEN-31). The Run 3 text above is kept unchanged. Tag for Run 9: REUSE (the role, its grants, the badge sign-in and the role ceiling are built and Closed). What remains is naming, the practitioner confirmation, and the two functions Run 3 deferred: seeing hold status and acknowledging a hold review. The hold table arrives in R5 (PEN-37); this amendment fixes the seam so R5 builds to it.

### Naming collision note (SAF-K4-08)

In code the role is `BaselineRoles.OperatorDriver = "Operator and Driver"` (Modules.Tenancy.Contracts/TenancyContracts.cs:133), flagged by `app.app_user.is_operator_driver`. The word "Operator" alone is the platform staff realm: `Modules.Platform/OperatorAuthService.cs`, `ActorKind.Operator` (SharedKernel/Core.cs:59), `Api/Endpoints/OperatorEndpoints.cs`. From Run 9 on, every entry, spec, test name and screen string written for this role says "Operator and Driver role" (the Module K row text and WOM-41 keep the short word "Operator"; AM-10 records the mapping). No Run 9 identifier for this role uses the bare word, and a sign-only or external account (PEN-25, PEN-33) is never given this role.

### Remaining work

1. Wording and mapping only: AM-10 replaces "exact scope to be confirmed" in WOM-41 with the PEN-31 scope. No code change for it.
2. Pin the grants. The role holds exactly assets.view, meters.view and create, requests.view and create, comments.view, checklists.execute (TenantProvisioning.cs:65-69). A structural test lists them and fails when a later round adds a grant, so R5 and R7 additions are deliberate.
3. Hold-view hook (arrives with R5, PEN-37). Seeing a hold needs no new grant: `assets.view` at the site already lets the role read the asset, and the hold status is part of the asset detail and the scan landing payload that R5 builds. R5 must apply the oracle-free seam (PEN-32, D14): a hold that a visibility rule hides from the role answers the same 404 and never appears in counts. "The assets it runs" is defined as the assets at the sites in the role's site scope (existing `assets.view` site rule); a narrower definition by open custody (`app.custody_record`, M028) is a later refinement and needs a practitioner (PK10).
4. Acknowledge-a-review hook (arrives with R5, PEN-37). R5 owns `app.hold_review_ack` and the endpoint `POST /holds/{id}/acknowledge`. The seam fixed here: the endpoint requires `assets.view` at the hold's site, accepts only a person actor (people-only rule, PEN-24), stores who, when and the review reference, and writes `assets.hold.review_acknowledged` in the same transaction. No verb or area is widened for the role.
5. DVIR (driver vehicle inspection report) stays with the Fleet pack; the role completes it through `checklists.execute`.
6. Practitioner confirmation (PK10) remains owed and is listed for Gate 5 as an open item; least privilege holds until then. SAF-K4-11: the role also holds `checklists.execute` and `meters.create`, which the K text calls "operator-level checks" and does not mention (meters); to be confirmed with the same practitioner.

### SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off.

- Terrence Boudreaux [SME]: a driver must see "held" before taking the vehicle out, and a hold the driver cannot see is worse than none; acknowledging a hold review has to be a one-step action on the phone.
- Priya Nair [SME]: the grants are pinned by test so a later feature cannot widen a shared-device role by accident.

### Acceptance (added)

#### PEN-31-AC6: Grants are pinned

- **Given** the baseline Operator and Driver role
- **When** the structural test reads the baseline definition and the permissions of a freshly provisioned organization
- **Then** the role holds exactly assets.view, meters.view and create, requests.view and create, comments.view, checklists.execute; any added grant fails the test with the grant named

#### PEN-31-AC7: Ceiling and naming (negative)

- **Given** an administrator editing the Operator and Driver role and an external auditor account created under PEN-33
- **When** the administrator adds export or administer to the role, and tries to assign the role to the external account
- **Then** the first is refused with `role_scope_operator` as today, the second is refused 422 `external_role_not_read_only`, and no role assignment row is written

#### PEN-31-AC8: Hold status visible to the role (built with R5, red-first test written in R5)

- **Given** a hold on asset "Truck 14" at site Houma placed on 2026-12-01 09:00 (America/Chicago) and a badge-signed Operator and Driver at Houma
- **When** they open the asset or scan its QR
- **Then** the hold status and reason are shown and no cost or rate field appears; an Operator and Driver at site Raceland gets 404 for the same asset id, identical to an unknown id

#### PEN-31-AC9: Acknowledge a hold review (built with R5)

- **Given** the same hold and the Houma Operator and Driver
- **When** they call `POST /holds/{id}/acknowledge` twice with the same client operation id
- **Then** one acknowledgment row exists, `assets.hold.review_acknowledged` was written once in the same transaction, the second call returns the first result, and a service account calling the endpoint gets 403 `person_only`; an organization B user gets 404

### Deferred

AC8 and AC9 depend on the hold record (PEN-37) built in round R5; the criteria are fixed here so R5 builds to them. Reason: no hold table exists before R5 (grounding K4 SAF-K4-10, K5 PEN-37). Who builds: the R5 Developer round. Practitioner confirmation of the scope (PK10) is not a build item.

## Progress (Run 9 R4)

- AC1-AC7 built in R4 (commits 971dbe3 red, 6fe4849 code); AC8 and AC9 need the hold record (PEN-37) and are built in R5, so the entry stays Open until R5.

## Resolution (Run 9 R5)

- Evidence (commits on feature/20261112-wrenchwell-run9): red tests b045fa0 (QA, before the code) and the QA fix 3b5867e; code a40422a (checkpoint), bb28c22 (M099 and the R5 backend), 40fe4c2 (screens), a34b9c5 (disclosed amendments K690, K691).
- Suites: unit 2211/2211; structural Run9RoundR5 91/101 red -> 101/101, regression slices 227/228 then 118/118 after the openapi regeneration; integration R5 119/119 red -> 119/119 (isolation 60/60 after the QA fix), Permit|StartGate|Checklist 215/216 (the same test), Document|Asset 269/269, Location|Timeline 86/86, Reminder|Notification 50/50, Report|Kpi|Compliance 155/155, Isolation 1465/1466 then K690 (23/23), Run9.R3|R4|R4Fix|R5 341/341; frontend R5 specs 20 red -> 20/20, full 1999/1999; ng build initial 599.00 kB of 600 kB; E2E run9-r5 first pass 3/3, then 3/3 twice, route sweep 2/2 (staff 104/112, operator 10/11, 0 errors), run9-r1..r4 + assets-r4 + locations-r4 18/18; 0 failed requests on the new pages.
- Disposition: resolved and verified by the automated suites and the live E2E on the Developer's own stack. Permits, holds, documents and the mothballed status are RS for Scott (Gate 5: K532-K545, K667-K691). Several screens are API-only in R5 (finding R9-F19). The orchestrator closes after merge.
- This entry: AC1-AC7 in R4 (6fe4849); AC8 and AC9 with the R5 hold record (bb28c22).
