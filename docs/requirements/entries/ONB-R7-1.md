---
id: ONB-R7-1
title: "Users import: pending invitations only, through the import wizard (PLT-31 leftover)"
module: "Platform (H) - Import; Identity (users)"
priority: Should
phase: run7
slice: S6
status: Resolved
source: "Business_Requirements/cmms-business-requirements-H-platform.md:75 (PLT-31 lists users); Run 6 PLT-31-AC8 and PLT-54-AC5 (no users import, D20); Runs/Run7/work/stage3/grounding_B.md ONB-R7-1; code Modules.Identity/UserAndRoleServices.cs:92-153, GrantCeiling.cs, Modules.Imports.Contracts/ImportContracts.cs:13-45, Data/Seed/system-seed.json:292"
parent: "PLT-31 and PLT-54 (Run 6, partial by ruling D20). Round R3 (onboarding)."
decisions: ["RB-1", "RB-2", "RB-3", "RB-4", "RB-5", "RB-6", "RB-7", "RB-8", "RB-15", "D20 (reversed on purpose)", "D90 and D91 (grant ceiling)", "D27"]
owner-overlap: "PLT-15 (users, invitations), PLT-16/17 (roles, ceiling), PLT-31 (catalog), PLT-54 (onboarding people step), PLT-22 (audit), ONB-R7-5 (column mapping applies to this kind too)"
screens: ["scr-idn-user-list", "scr-ast-import-wizard", "scr-ast-import-detail", "scr-imp-catalog", "scr-wiz-onboarding"]
components: ["UserImportTemplate (new, Modules.Identity)", "UserService.InviteAsync (REUSE, optional import batch argument)", "GrantCeiling (REUSE)", "ImportService (REUSE)", "ImportExportCatalog (REUSE, note changed)", "M075 CHECK widening", "rule data imports.users"]
---

# ONB-R7-1 - Users import (pending invitations only)

## Requirement

The H-platform text for PLT-31 lists users among the import kinds; Run 6 left it out on purpose (D20). This entry builds it in the conservative shape (RB-1 to RB-8): a CSV row becomes a PENDING INVITATION through the existing invite code, never a user with a password.

**REUSE (confirmed):** `Modules.Identity/UserAndRoleServices.cs:92-153` `InviteAsync` (duplicate email check, role-at-invite needs `users.administer` :104-107, grant ceiling :115-117, `invitation.ttl_hours` :140, audit `user.invited` :149, mail through `INotifier` only when configured :160-171, person-only :101); `GrantCeiling.cs`; `WithdrawInvitationAsync` :238-248 (undo); the framework `IImportTemplate` contract (`ImportContracts.cs:13-45`), `IImportRowLimit` (`:100`), `IImportBatchObserver` (`:82`), error file, dry run (rolled back), batches list; catalog (`Reporting/ImportExportCatalog.cs:62-111`); `system-seed.json:292-` template seed.
**NET-NEW (not found by users TargetKind, bulk invite, CSV people, resend, reissue):** `Modules.Identity/UserImportTemplate.cs`; seed row `users` v1 and columns (spec 5.1: external_key, full_name, email, employee_number, role, all_sites, sites, primary_site); M075 widening of `platform.import_template_target_kind_check` (last widened M071, `M071_ReportingReportsDashboards.sql:541-542`); rule data `imports.users` key `max_rows` 200 and `daily_max` 2000; `InviteAsync` gains an optional `ImportBatchId` argument (default null) written into the `user.invited` payload (`import_batch_id`, `source: import`); an "Import people" link on the Users list; the people step second link in onboarding (RB-15); catalog note text.

Behaviour: per row, resolve `role` by NAME among active roles of the organization and `sites` by site code, then call `InviteAsync` inside the batch transaction. The dry run runs the same code and rolls back (framework contract), so ceiling, duplicate and role errors show before commit. Create-only: `update` mode is refused at staging. The accept link is dropped (not returned, not stored, not in rows or the error file; RB-3). Commit is refused 409 `mail_not_configured` when the organization has no mail server; the dry run shows the same as a warning. Limits 200 rows per batch and 2000 invitations per 24 hours by import. A service account cannot run it.

## SME lens notes

AI persona lenses, not experts. Tags: [V] read, [SME], [INF], [U].
- Priya Nair [SME]: loading a hundred technicians by hand is the week-one blocker; the import is useful only if it cannot create access the administrator could not give by hand [INF].
- Walter Fontaine [SME]: an invitation a nobody can accept (no mail) is a silent failure; refusing the commit says so up front [INF].
- The row limit 200, the daily 2000 and the mail rule are orchestrator defaults, to confirm (RB-3, RB-4) [U].

## Acceptance

### ONB-R7-1-AC1: Red test, a valid file makes pending invitations only
- **Given** an organization with mail configured, an Administrator, and a 5-row users file (names, emails, one row with role "Technician" and a site code)
- **When** the Administrator uploads, runs the dry run, then commits
- **Then** the dry run writes nothing (user and invitation counts unchanged), the commit creates 5 users with status `invited` and 5 pending invitations, no password hash, no session, five `user.invited` events carry `import_batch_id` and `source: import`, five notification outbox rows exist, and no response, staged row, error file or audit payload contains an accept link or token (`R7UsersImportTests`)

### ONB-R7-1-AC2: Role above the importer's grant is a row error (negative)
- **Given** a Site Supervisor holding `users.create`, `users.administer` and `imports.create` on Site A only, and a file whose row 3 names an "Administrator" role and row 4 names Technician on Site B
- **When** the supervisor runs the dry run and the commit with skip bad rows on
- **Then** rows 3 and 4 are row errors naming the `role` or `sites` column with the ceiling text, nothing is written for them, the other rows are created, and with skip bad rows off the whole batch is rejected with no invitation created

### ONB-R7-1-AC3: A role needs users.administer (negative)
- **Given** a person holding `users.create` and `imports.create` but not `users.administer`
- **When** a file with one row without a role and one with a role is imported
- **Then** the row without a role is created as an invitation with no role, the row with a role is a row error "Attaching a role needs the users administer permission", nothing else changes

### ONB-R7-1-AC4: No mail server, no commit
- **Given** an organization with no mail server configured and a valid file
- **When** the dry run and then the commit are requested
- **Then** the dry run succeeds with a warning that invitations cannot be delivered, the commit answers 409 `mail_not_configured`, the batch stays a draft and no user is created

### ONB-R7-1-AC5: Create-only, duplicates and limits
- **Given** an existing active user alice@example.com, a file with alice, a second row repeating a new email, a 201-row file, and 2000 invitations already made by import today
- **When** each is uploaded
- **Then** alice is a row error "A user with this email already exists", the repeated email is "Another row of this file has the same email", mode `update` answers 422 `import_mode_not_supported`, the 201-row file answers 422 `import_too_large` with rowCount and maxRows and stores nothing, and the daily bound answers the same code

### ONB-R7-1-AC6: Service account refused, person only
- **Given** an API key of a service account holding `imports.create` and `users.create`
- **When** it uploads a users file
- **Then** the answer is 403 `person_only`, no batch is stored and nothing is audited as an import

### ONB-R7-1-AC7: Undo withdraws pending invitations only
- **Given** a committed users batch where one person has accepted
- **When** an administrator asks undo-check and then undo
- **Then** the check names the accepted row as the blocker and undo is refused for the whole batch; for a batch with no accepted row undo withdraws every pending invitation, audits `invitation.withdrawn` per row, the people stay listed as invited, and no record is deleted

### ONB-R7-1-AC8: Isolation and row visibility (negative)
- **Given** organization A's users batch, a user of organization B, and a user of A holding `imports.view` but not `users.view`
- **When** B requests A's batch, rows and error file, and the A user opens the batch rows
- **Then** B gets 404 on each (the isolation class has NC1_ and NC2_ methods with a failing negative control), the A user sees the batch header and counts but the rows endpoint answers 403, and a site code or role name of organization B in A's file is the same "not found" row error as a typo

### ONB-R7-1-AC9: Existing imports and the Users screen unchanged
- **Given** the twelve existing import kinds, the single invite on the Users screen and the Run 6 onboarding sequence
- **When** the CHECK is widened and the template registered
- **Then** every existing kind imports as before, the single invite still returns the accept link to the administrator once, the onboarding sequence kinds are unchanged and its people step shows both links, the catalog lists `users` with its verbs and limit and the amended tests (`R3ImportExportCatalogTests` line 44, `imports-exports.spec.ts` line 45, the strings note) assert the new truth

## Permissions

Upload and staging: `imports.create` plus `users.create` (the template permission). A row naming a role: `users.administer` at the sites named, plus the grant ceiling. Batch rows: `imports.view` plus `users.view`. Undo: `imports.create` plus `users.administer`. No new verb.

## Blast radius

`InviteAsync` (optional argument, behaviour unchanged for the Users screen), the framework registry (template count in the structural test goes from twelve to thirteen), M075 CHECK, catalog, onboarding people step copy, three pinned tests. Risk Medium (identity). Roll back: remove the template; invitations already made are ordinary.

## Screens

`scr-idn-user-list` (Import people link), `scr-ast-import-wizard`, `scr-ast-import-detail`, `scr-imp-catalog`, `scr-wiz-onboarding`. No new screen.

## Out of scope here

Passwords, MFA, teams, qualifications, update mode, deactivation by file, a re-issue link action (RB-3 lean), SSO provisioning.

## Open questions

- May the commit run without a mail server (RB-3 lean: no)?
- Should the daily bound count by organization or by actor (built: organization)?

## Test notes

unit: column parsing, `sites` split, name resolution. structural: template kinds equal the CHECK list, no token field in the template result, M075 hash in `migrations.lock.json`. integration: every AC above (first-class negative control for B). frontend: Users list link states (with and without `imports.create`). e2e: chain `run7-b1` part 1.

## Resolution (Run 7 Developer)

- Evidence: commit e8d2e3a (backend) and c84c183 (frontend). Run7 R3UsersImportTests red first then green (pending invitations only, row errors, create only, person only, mail required, 200/2000 rule data, undo withdraws); vitest users and wizard specs; Playwright run7-r3 people import through the mapping step up to the dry run. NOT DEMONSTRABLE on the developer stack: the commit (409 mail_not_configured by design, RB-3; owed live with a mail server).
- Disposition: resolved, verified by targeted integration, structural, unit and E2E runs on the developer stack (Gate 4 full regression owed)
