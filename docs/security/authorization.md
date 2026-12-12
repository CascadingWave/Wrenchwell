# Authorization

What a signed-in person may do is decided on the server for every request. The web app hides actions a person cannot
take, but that is convenience only; the API decides.

## Permissions: areas and actions

- A permission is an **area** plus an **action** (`backend/src/Wrenchwell.Modules.Access.Contracts/AccessContracts.cs`).
  Areas include organization, sites, locations, assets, asset classes, transfers, imports, labels, documents, meters,
  users, roles, teams, qualifications, delegations, service accounts, audit, records, configuration, notifications,
  data quality and (Run 2) custody. Actions are view, create, edit, approve, sign, close, export and administer.
- Roles hold permissions; people hold dated role assignments, each for all sites or for named sites (PLT-16).
- `IAccessEvaluator` (`backend/src/Wrenchwell.Modules.Access/AccessEvaluator.cs`) turns a person's current assignments
  and role permissions into effective access: a set of `area.action` grants, each with the sites it applies to.

## Every endpoint carries an access marker

- Endpoints declare one of three markers (`backend/src/Wrenchwell.Api/Infrastructure/Pipeline.cs`
  `EndpointExtensions`): `.Requires(area, action)`, `.SignedIn()` or `.Public()` (sign-in, invitation acceptance,
  health). `PermissionFilter` enforces the first two: no session means 401; a missing permission means 403.
- A structural test enumerates every endpoint of the API host and fails if one carries no marker, with a control
  proving an unmarked endpoint is detected (`backend/tests/Wrenchwell.Tests.Structural/EndpointMetadataTests.cs`).

## Site scope

- Inside a module, record-level checks use the site of the record: `HasForSite(area, action, siteId)`
  (`AccessContracts.cs`; for assets `backend/src/Wrenchwell.Modules.Assets/AssetAccess.cs`).
- **Out of scope looks the same as missing.** A record at a site the person cannot view answers 404, exactly like an id
  that does not exist (`AssetAccess.EnsureVisibleAsync`), so the existence of records at other sites is not disclosed.
  A person who can view but not change gets 403 with a reason.
- Scanning a label resolves the asset's short code only within the person's organization; another organization's
  code, and a site-scope miss, answer 404 (decisions D60, D69; test
  `AST04_S6_GivenOrgBLabel_WhenOrgAScansOrTypes_Then404WithNoDisclosure` in
  `backend/tests/Wrenchwell.Tests.Integration/Labels/LabelPrintTests.cs`).
- Background jobs run as the reserved system actor, which is not limited by site.

## Creator cannot approve

The person who created something cannot also approve it (decisions D33, D34, D46):

| Action | Rule | Code |
|---|---|---|
| Legal hold release | Always two-person: the person who placed the hold cannot release it, nor can their delegate on their behalf (R6j C3, D90) | `backend/src/Wrenchwell.Modules.Retention/RetentionService.cs` `ReleaseHoldAsync`, `IApprovalPolicy.EnsureSeparateApprover` |
| Purge policy approval | Always two-person: the creator of the draft cannot approve it, nor can their delegate on their behalf (R6j C3, D90) | `RetentionService.cs` `ApproveAsync`, `IApprovalPolicy.EnsureSeparateApprover` |
| Retention override proposal approval | Always two-person (D84, R6f observation 7): retention governs regulated records | `RetentionService.cs` `ApproveProposalAsync`, `IApprovalPolicy.EnsureSeparateApprover` in `backend/src/Wrenchwell.Modules.Config/ConfigChangeLog.cs` |
| Rule draft approval | Always two-person (D84, R6f observation 7) | `backend/src/Wrenchwell.Modules.Rules/RulesService.cs` `ApproveAsync` |

Approving through a delegation on the creator's behalf counts as the creator approving. Since R6j (decision D90) this
holds for every row of the table: hold release and purge approval used to compare only the acting user's id and now go
through `IApprovalPolicy.EnsureSeparateApprover` like the other two (tests `R6j_C3_*` in
`backend/tests/Wrenchwell.Tests.Integration/Records/R6jRetentionDelegationTests.cs`). The organization setting
`creator_cannot_approve` (rule set `platform.approval_defaults`) is kept and still recorded, but no approval type in S1
lets a creator approve their own change any more (D84 answers the D46 open question for retention: never).

## Platform operator console (PLT-43)

The operator console is for running the installation (registering organizations, limits, offboarding). By default it
**cannot see tenant data**:

- **Separate realm.** Operators sign in with their own accounts, their own cookie (`__Host-ww_operator` with TLS) and
  their own authentication scheme, which is never the default. An operator cookie never opens a staff route, and a
  staff cookie never opens an operator route (`backend/src/Wrenchwell.Api/Infrastructure/OperatorAuth.cs`).
- **Separate database role.** The console connects as `ww_operator`, which has USAGE on the `platform` schema only and
  therefore cannot query tenant tables at all (`backend/src/Wrenchwell.Data/Migrations/Sql/M001_Foundations.sql`).
- **Structural tests** fail if any operator source file uses the tenant data context, if any operator module type takes
  it, or if any `/api/v1/operator` route is outside the operator realm
  (`backend/tests/Wrenchwell.Tests.Structural/OperatorBoundaryTests.cs`; behaviour tests in
  `backend/tests/Wrenchwell.Tests.Integration/Operator/OperatorRealmTests.cs`).
- **Tenant-side effects of operator actions** (creating the baseline and first administrator invitation, usage refresh,
  offboarding export and purge) run in the API host through `IUnitOfWork` as the reserved system actor with actor kind
  "operator", inside that organization's tenant scope, and return only numbers, statuses and references, never business
  content (`backend/src/Wrenchwell.Hosting/PlatformRegistration.cs`; decision D46). They appear in the organization's
  audit trail and correlate with the platform action log by request id.
- A support-grant table (`platform.support_grant`) exists in the registry and the console can list grants; S1 code
  provides no path by which a grant gives an operator tenant data (the boundary tests above apply).

## Escalation guards (R6f, decision D84)

- **Invitations (finding 1).** `users.create` invites a person holding no role; attaching a role at invite needs
  `users.administer`, exactly like assigning one. Only a person invites, so a one-time accept link is never returned to
  a service account (`UserService.InviteAsync`; tests `R6f_F1_*` in `R6fAccessFixTests.cs`).
- **Service accounts (finding 2).** Machine scopes are view, create, edit and export, never in the users, roles, teams,
  service accounts, delegations, configuration or organization areas; the key validator drops such scopes from accounts
  stored before the fix. A person may give an account or a key only scopes they hold themselves on all sites (keys act
  on every site). A non-person actor never widens a role (the D81 rule extended) (`ServiceAccounts.cs`, `RoleService.SaveAsync`; tests `R6f_F2_*`).
- **Teams (finding 3).** Adding a member to a team that carries live role grants needs `users.administer` and nobody adds
  themselves; teams without role grants stay open to `teams.edit` (`TeamService.AddMemberAsync`; test `R6f_F3_*`).
- **Delegations (finding 4).** Creating a delegation for another approver never names the creator as the delegate
  (`DelegationService.CreateAsync`; test `R6f_F4_*`).
- **Rule data (finding 5; corrected by R6g items 3 and 4, decision D87).** Platform-only rule sets (list and reasons in
  `RuleSets.PlatformOnly`, `backend/src/Wrenchwell.Data/RuleLookup.cs`): `platform.security_defaults`,
  `platform.identity_defaults`, `platform.request_limits`, `platform.operations_defaults`, and since R6g
  `platform.operational_defaults` (upload content types and sizes, page size, import rows, logo limits) and
  `platform.notification_defaults` (delivery retries, batch size, mail timeout). Left overridable on purpose:
  `platform.approval_defaults` (the organization's own creator-cannot-approve setting; rule and retention approvals are
  two-person regardless) and `platform.location_defaults` (a display warning, not a limit). For these sets an organization
  draft is refused (`RulesService.DraftAsync`), approving an organization draft is refused with 409
  (`RulesService.ApproveAsync`), and the as-of lookup ignores any organization version, so a version drafted or approved
  before the fix no longer takes effect (`RuleLookup.GetAsync`). One exception: `platform.request_limits`, of which the
  operator may install a version for one organization (PLT-49 AC1, `RequestLimits.cs`); organizations cannot draft or
  approve one, and the lookup honours an installed one (`RuleSets.OperatorInstalledPerOrganization`). Residual: an
  organization version of `platform.request_limits` approved by the organization before R6f would still apply; no
  installation existed before R6f, and the operator can list such versions with
  `SELECT org_id, version, approved_by FROM rules.rule_set WHERE org_id IS NOT NULL AND name = 'platform.request_limits'`.
  For every other platform-only set the R6f note that "an operator may still install an organization version directly"
  no longer holds: such a version is ignored. An organization version cannot start before
  the organization's business date (`RulesService.DraftAsync`; tests `R6f_F5_*` in `R6fRuleOverrideTests.cs`, `R6g_3_*`
  and `R6g_4_*` in `R6gRuleOverrideTests.cs`).

## Role grants have a ceiling (R6j C1, decision D90; one shared ceiling since R6k, decision D91)

A person may widen anyone's access only within their own rights. One shared check in the Identity module,
`GrantCeiling` (`backend/src/Wrenchwell.Modules.Identity/GrantCeiling.cs`), is called by every path that widens access:

| Path | Where | Rule |
|---|---|---|
| Assign a role to a user | `UserService.AssignAsync` | role within the ceiling at the requested scope |
| Invite with a role | `UserService.InviteAsync`, before any user or invitation is written | same; an unknown or retired role is a 422 field error on `roleId`, answered before the ceiling (R6k F7) |
| Grant a role to a team | `TeamService.AssignRoleAsync` | same as a user grant: a team grant counts toward every member's access (R6k F1) |
| Add a member to a team that carries roles | `TeamService.AddMemberAsync` | every role the team carries must be within the ceiling at that grant's own scope, before the member is added (R6k F1); the R6f rules stay (users.administer, no self-add) |
| Create or edit a role | `RoleService.SaveAsync` | every permission **added** must be held by the editor on **all sites** (a role has no site, so a widening reaches every holder everywhere); narrowing is allowed; the self-hold rule (D81, R6f) stays (R6k F2) |

The ceiling for a role grant (user, invitation, team, team membership):

- every permission of the role must be one the granting person holds themselves on at least the requested scope: for a
  grant on **all sites**, each permission on all sites; for **named sites**, each permission on every requested site;
- `users.administer` on the same scope: on all sites for an all-sites grant, on every requested site for a named-site
  grant (R6k F3);
- only the person's own grants count (role assignments and team roles). Delegated rights (PLT-17) are approve-only and
  never a right to grant, so they are not counted;
- refused with 403 before anything is written (no user, no invitation, no accept link, no grant, no membership, no
  role change);
- the check applies to evaluated actors (people and service accounts). The operator console provisioning the first
  administrator and system jobs are not evaluated. An organization-wide Administrator holds every permission on all
  sites, so nothing changes for them.

Before R6j a person whose `users.administer` / `users.create` grant was limited to one site, or who held a custom role,
could invite a mailbox they control with the Administrator role on all sites and receive the accept link. Before R6k the
same person could reach the same result through a team (grant Administrator on all sites to a team, then add the
mailbox), and a `roles.edit` holder could add to a role permissions they never held. Tests `R6j_C1_*` in
`backend/tests/Wrenchwell.Tests.Integration/Identity/R6jRoleCeilingTests.cs` and `R6k_F1_*`, `R6k_F2_*`, `R6k_F3_*`,
`R6k_F7_*` in `backend/tests/Wrenchwell.Tests.Integration/Identity/R6kGrantCeilingTests.cs`.

## Organization-wide reads and exports need the permission on all sites (R6h SR1, decision D88)

A role assignment can be limited to named sites, and so can the `records.export`, `audit.view` and `audit.export`
grants it carries. Data that is not filtered by site therefore needs the permission on **all sites** (an own grant, the
rule of import batches, R6f finding 6); a grant limited to named sites is refused with 403, audited as an access denial.

- **Exports** (`ExportService`): the complete organization export (`tenant_full`) and the audit packet need
  `records.export` on all sites; a refusal creates no manifest and no job. The single-record export of an
  organization-level record (user, role, legal hold, purge policy: every allow-listed record type that is not a site,
  location or asset) needs it too. That refusal is 403, not 404: it depends on the requester's grant only and is given
  before the record is read, so an existing and a never-existing id get the same answer. Site-bound records keep the
  D53 rule (404 when the record's site is outside the grant).
- **Export list, detail, download and hash check**: a person with `records.export` on all sites sees every export.
  Anyone else sees single-record exports they requested themselves and single-record exports of a site, location or
  asset on one of their export sites; never a complete export or an audit packet (also not one they requested while
  they still had all sites). A hidden export answers 404, identical to a missing one.
- **Audit viewer and security events** (`GET /audit/events`, `GET /audit/events/{id}`, `GET /audit/security` with
  `audit.view`; `POST /audit/security/export` with `audit.export`): the routes carry `.OnAllSites()`
  (`AllSitesFilter` in `Pipeline.cs`). Audit events are organization-wide (most carry no site), so they are not
  filtered by site; a site-limited auditor is refused rather than shown a partial trail. Chain seals and verification
  (`/audit/seals`, `/audit/verify`) show no event content and are unchanged.
- Tests: `R6h_SR1_*` in `backend/tests/Wrenchwell.Tests.Integration/Assets/ExportSiteScopeTests.cs`.

## Qualification evidence files (Run 2 C-03, decision D4, ruling Q2)

- Attach, replace and remove need `qualifications.edit`; download needs `qualifications.view` (the same rules as the
  qualification record itself). There is no "team lead" in the data model, so no extra reader exists (ruling Q2).
- A qualification is addressed under its person (`/users/{userId}/qualifications/{id}/evidence`); another person's or
  another organization's id answers 404. Every download is audited (`identity.qualification.evidence_downloaded`).
- The file always travels in a multipart body, never in a URL. Downloads are attachments with
  `X-Content-Type-Options: nosniff`, `Content-Security-Policy: default-src 'none'; sandbox` and
  `Cache-Control: private, no-store`. Files are NOT scanned for malware in Run 2 (documented limit; `scan_status`
  stays `not_scanned`): only PDF, PNG and JPEG are accepted, the content must match the type, and the file service's
  size and storage limits apply. A licensee may scan the files volume with its own tools.

## Child assets in retire and transfer (Run 2 R3, decision D13)

Retiring a parent (children retired or detached), requesting a transfer with children following and completing it
change child assets. Before anything changes, every child the action reaches is checked: `assets.edit` at the child's
own site and the child's edit restriction (`AssetService.EnsureChildrenEditableAsync`). One failure refuses the whole
action with 403 "Child assets at a site you cannot change." (no child or site named) and nothing changes. The shared
parent check (`EnsureEditableAsync`) is unchanged. Tests: `LR3_*` in `backend/tests/Wrenchwell.Tests.Integration/Run2/ChildSiteScopeTests.cs`.
This is a behaviour change: a site-limited user who could retire or transfer across sites before now gets 403.


## Custody of portable assets and tools (Run 2 AST-30 / INV-29, decision D12)

- **The custody area.** A new permission area `custody` (`Areas.Custody` in `AccessContracts.cs`; seeded in
  `backend/src/Wrenchwell.Data/Seed/system-seed.json`). Routes are in
  `backend/src/Wrenchwell.Api/Endpoints/CustodyEndpoints.cs`: list, lookup, conditions, one record and the asset's
  custody history need `custody.view`; check-out needs `custody.create`; check-in and due-date change carry the
  `custody.view` marker and the service applies the holder and checker rule below. There is no DELETE and no PUT route
  on a custody record (structural test `Custody_Routes_*` in `backend/tests/Wrenchwell.Tests.Structural/Run2RoundETests.cs`).
- **Default grants of the baseline roles** (`TenantProvisioning.Definitions`): Administrator every custody permission;
  Planner view, create, edit; Supervisor view, create, edit, administer; Technician view, create; Auditor view;
  Operator and Driver, Storeroom and Requester none. An organization that existed before Run 2 receives these grants
  once, from the Worker's baseline upgrade at start (see "Baseline upgrade" below).
- **Site scope.** Every check uses the site recorded on the custody record (the asset's site at check-out). A record at
  a site where the person has no `custody.view` answers 404, like a missing id. The asset page shows that an asset is
  out; the holder's name is shown only with `custody.view` at that site.
- **Holder and checker rule** (`CustodyService` in `backend/src/Wrenchwell.Modules.Assets/Custody.cs`):

| Action | Who may | Extra condition |
|---|---|---|
| Check out for yourself | `custody.create` at the asset's site | the class is portable; the asset is live and not out of service; no open record (one open record per asset, `ux_custody_open_asset`) |
| Check out for someone else | `custody.create` and `custody.edit` at the site | the holder is an active person with `assets.view` at the site; the holder is notified |
| Check in | the holder, the person who checked it out, or `custody.edit` / `custody.administer` at the site | someone who is neither holder nor checker and holds no `custody.edit` must give a reason; taking the asset out of service at check-in needs condition "damaged" and `assets.edit` at the site |
| Change the due date | the holder, the person who checked it out, or `custody.edit` at the site | anyone else than holder or checker must give a reason |

- **Guard on other asset actions** (`CustodyGuard`): retire, dispose, transfer and moving the asset to a class that is
  not portable are refused with 409 `asset_checked_out` while a custody record is open (children included where the
  action reaches them); clearing "portable" on a class with open records is refused with 409 `class_has_open_custody`.
- Every transition writes one audit event in the same unit of work (`assets.custody.checked_out`, `checked_in`,
  `due_changed`, `overdue_flagged`). Tests: `Custody_*` in `backend/tests/Wrenchwell.Tests.Integration/Run2/CustodyTests.cs`
  and `CustodyJobTests.cs`.

### Baseline upgrade of existing organizations (Run 2 fork F16)

Provisioning skips a baseline role that already exists, so an organization created before Run 2 would never get the
custody grants. `TenantProvisioning.EnsureBaselineUpgradesAsync`, run by the Worker once at each start
(`backend/src/Wrenchwell.Hosting/TenantBaselineUpgrades.cs`) for every active or suspended organization, gives each
active baseline role the custody grants of its definition **only when the role never held any custody grant** (live or
ended), so an administrator's removal stands. It never removes a grant and never touches a custom role. Each changed
role gets one `role.updated` audit event by the system actor naming the added grants; the step also creates the
"Custody condition" configuration list. It is idempotent. Test:
`GivenOrganizationWithoutCustodyGrants_WhenUpgradeRuns_*` in `backend/tests/Wrenchwell.Tests.Integration/Run2/CustodyRecordIsolationTests.cs`.
