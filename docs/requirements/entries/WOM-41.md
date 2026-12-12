---
id: WOM-41
title: "Baseline roles and permission per action"
module: "Work orders (WOM)"
priority: Must
phase: run3
slice: S2
status: Closed
resolution: "R6 (R6a red 26ceb49, code 7caca55, E2E fix fd23497; R6b red 26f5bef, code and R6 close commit); full suite 3811/3811 (unit 1432, structural 187, integration incl. Run3 1270), frontend 738/738, E2E 154/154 on a fresh database (run3-r6a, run3-r6b green; MOB-24 3 taps measured by the Playwright harness at 320 x 640, not practitioner-validated), 0 failed requests on 36 Run 3 pages, on the Developer stack; resolved, not yet live-verified by the orchestrator"
source: "Runs/Run3/work/s2_rows.md row WOM-41; docs/requirements/modules/cmms-business-requirements.md line 114; PR03 8.2; CG-25"
parent: "WOM-41 (Module A). Evidence INF; CMP 2/4; PR03 8.2. Open: detailed in Module H."
decisions: ["Addendum D12", "Addendum D17", "R-15"]
owner-overlap: "Platform roles (PLT-16/17/53) own the engine; PEN-31 owns the Operator scope; every WOM and WRQ action consumes the matrix"
screens: ["scr-wom-list", "scr-wom-detail", "scr-wrq-queue"]
components: []
---

# WOM-41 - Baseline roles and permission per action

## Requirement

Full source text: "Baseline roles: Requester, **Operator** (runs equipment; submits requests and operator-level checks, does not execute work orders; exact scope to be confirmed with a practitioner), Technician, Planner/Scheduler, Supervisor/Approver, Storeroom, Administrator, Read-only/Auditor, with permission per action. Custom roles are a later extension."

Permission areas added: requests, work_orders, checklists, comments (each with view, create, edit, administer plus verbs such as work_orders.assign, work_orders.verify, work_orders.reopen, requests.triage). There is no new screen: the matrix is enforced on scr-wom-list, scr-wom-detail and scr-wrq-queue and edited in the existing role screens.

REUSE: baseline roles already seeded (Tenancy.Contracts/TenancyContracts.cs:113-123; grants in TenantProvisioning.cs:19-40), the 8 fixed actions (view, create, edit, approve, sign, close, export, administer), `.Requires(Areas.X, Actions.Y)` and the structural endpoint-metadata test, `EffectiveAccess.HasForSite` [V grounding_A section 4]. NET-NEW: the `requests` and `work_orders` areas (and checklists, comments), added in four places: the Areas constants (AccessContracts.cs), system-seed.json `permission_areas`, `TenantProvisioning.AllAreas()` and role Definitions, and `UpgradeAreas` so existing organizations are backfilled (the Run 2 F16 lesson). Today Requester holds only assets.view and locations.view.

Decision (RS: roles): least privilege. Requester: requests create and view own. Operator: as Requester plus read visible comments; no work order execute, no cost or rate fields (omitted from API responses, not just hidden). Technician: work_orders view, edit own assigned, no verify of own work. Planner: create, edit, assign, requests.triage. Supervisor/Approver: approve, verify. Storeroom: view only until Run 5. Administrator: all except that administer and export cannot be selected on the Operator role. Auditor: view only and no edit action shown; auditor access expiry is a platform matter (CG-27) and out of scope.

## SME lens notes

AI persona lenses, not experts; no legal or compliance sign-off. Tags: [V] read this session, [SME] persona judgment, [INF] inferred, [U] unverified.

- Priya Nair [SME]: the Operator has no confirmed scope, so default to least privilege and test the omissions [V grounding_B1].
- Walter Fontaine [SME]: auditor access should expire (CG-27); not built here [V].
- Marcus Delacroix [SME]: a Technician who completed a safety-critical order must not see a verify action on it [V grounding_B1 seed].
- The Operator scope itself is [U]: to be confirmed with a practitioner (PK10).

## Acceptance

### WOM-41-AC1: Requester can submit and track, not execute

- **Given** a user with only the Requester role
- **When** they submit a request and call a work order start endpoint
- **Then** the request is created and listed in their own list, and the start call returns 403 with no state change

### WOM-41-AC2: Verify action absent for the completer (negative)

- **Given** a Technician who completed a safety-critical order
- **When** they open it and call the verify endpoint
- **Then** the verify action is not offered on scr-wom-detail and the call returns 403

### WOM-41-AC3: Read-only role cannot change anything

- **Given** a Read-only/Auditor user
- **When** they open an order and call any create, edit, transition or comment endpoint
- **Then** no edit action is shown, each call returns 403, and no audit event of a change is written

### WOM-41-AC4: Existing tenants are backfilled

- **Given** an organization created before Run 3
- **When** the upgrade runs at Worker start
- **Then** its baseline roles gain the new area grants, the run is idempotent, and an organization B role set is untouched

### WOM-41-AC5: Site scope and phone menu

- **Given** a Planner scoped to site 1 and a Technician on a 320 px phone
- **When** the Planner requests an order of site 2 and the Technician opens the menu
- **Then** the order answers 404, and the Technician sees My work but not planning, cost or rate screens

## Out of scope here

Custom roles, auditor access expiry (CG-27), the Operator hold and DVIR functions (later), the role administration screens themselves (Run 1).

## Open questions

- Operator scope is to be confirmed with a practitioner (PEN-31 owns the matrix); least privilege until then.

## Test notes

backend: permission-matrix test per role and action; structural endpoint metadata test. api: 403 and 404, cost fields omitted for Operator. e2e: menu per role, @phone.

## Run 9 amendment

AM-10 (Run 9 round R4, Addendum D25, PK10): the WOM-41 row now lists **Operator** (runs equipment; scope as stated in PEN-31: submits requests, completes operator-level checks and driver vehicle inspection reports, sees the out-of-service or hold status of the assets it runs, acknowledges a review of a hold; cannot execute work orders or see costs; still to be confirmed with a practitioner). In the product this baseline role is named Operator and Driver; the word Operator alone means platform staff. The earlier text above (including the quoted source text) stays; this entry stays Closed. The grants are pinned by PEN-31-AC6; the hold functions arrive with PEN-37 (R5). Recorded in docs/requirements/run9-amendment-log.md.
