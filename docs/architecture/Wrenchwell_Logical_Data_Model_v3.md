# Wrenchwell - Logical Data Model v3

**Verified against:** main 6507b61f (2026-12-10), live schema of the Run 19 database (342 tables, read-only catalog queries in [docs/architecture/tools/pdm-v3/catalog-queries.sql](tools/pdm-v3/catalog-queries.sql)), code read; how checked: every table was assigned to one domain by a script over the catalog snapshot (342 assigned, none twice, none missing), and every count in this file comes from a read-only query or command recorded in the Run 19 numbers file (`Runs\Run19\work\dev_scratch\facts\ldm_v3_numbers.md`, 2026-12-10).

**Supersedes.** This file replaces v2 as the logical data model. [v1](Wrenchwell_Logical_Data_Model_v1.md) and [v2](Wrenchwell_Logical_Data_Model_v2.md) stay next to it as history and are not edited. For the data model, v3 folds in the per-run architecture addenda for Runs 2 to 16: [Run 2](Wrenchwell_Run2_Architecture_Addendum_v1.md), [Run 3](Wrenchwell_Run3_Architecture_Addendum_v1.md), [Run 4](Wrenchwell_Run4_Architecture_Addendum_v1.md), [Run 5](Wrenchwell_Run5_Architecture_Addendum_v1.md), [Run 6](Wrenchwell_Run6_Architecture_Addendum_v1.md), [Run 7](Wrenchwell_Run7_Architecture_Addendum_v1.md), [Run 8](Wrenchwell_Run8_Architecture_Addendum_v1.md), [Run 9](Wrenchwell_Run9_Architecture_Addendum_v1.md), [Run 12](Wrenchwell_Run12_Architecture_Addendum_v1.md), [Run 13](Wrenchwell_Run13_Architecture_Addendum_v1.md), [Run 13b](Wrenchwell_Run13b_Architecture_Addendum_v1.md), [Run 14](Wrenchwell_Run14_Architecture_Addendum_v1.md), [Run 15](Wrenchwell_Run15_Architecture_Addendum_v1.md) and [Run 16](Wrenchwell_Run16_Architecture_Addendum_v1.md). There are no addenda for Runs 10 and 11; Runs 17 and 18 facts come from the drift record section 4.D. The addenda stay as the record of why each decision was made. Physical detail (keys, constraints, triggers, grants, row-level security per table) lives in [Wrenchwell_PDM_v3.html](Wrenchwell_PDM_v3.html). Columns live in the [data dictionary](../data-dictionary/README.md); this file names tables but does not copy column lists. The data dictionary's retention, grant and row-level security lines are not reliable (RF19-20, RS19-10); take those from the PDM v3. Differences between older documents and the code are listed in [run19-drift-record.md](run19-drift-record.md).

---

## 0. How to read this model

- The model is written from the code and the live schema, not from older plans. Where an older document and the code differ in a sensitive area, the code is described as built, in careful words, and the drift record id (RF19-n, RS19-n) is cited.
- Each domain section has: a short purpose, the main entities, the rules that matter, and a **Physical:** line. The Physical line lists every table of the domain as `schema.table`. Each of the 342 tables appears in exactly one Physical line.
- An entity entry reads: **Name** (`table`): what it means. Then its key relationships in words. Not every table gets its own entry; small child, lookup and working tables are named only in the Physical line.
- **Registered** means the table is named by at least one row of the record-type register `rules.record_type`. Every registered record type is retention-governed (section 4). **Regulated** is a flag on a record type, not on a table.
- **[OR]** means offline-ready: the table carries `client_time` (the time the device claimed). 65 tables do.
- **Insert-only** means the application role may add rows and read them, but not change them. 60 tables are insert-only for the application role. Many more are append-mostly: a trigger freezes a row once it reaches a final state.
- "Organization" and "tenant" mean the same thing (section 2.1).

---

## 1. Changes from v1 and v2

| # | Change | Where |
|---|---|---|
| 1 | Written from the live schema: 342 tables (app 303, platform 23, rules 10, audit 5, reporting 1) and 11 views, through migration M295 (209 applied migrations). v1 described 91 entities and v2 119; most of what v2 called "planned" is built. | 2, 3 |
| 2 | One section per functional domain (24 domains), each with a Physical line naming its tables. v1/v2 entity codes (P1, I6, K7 ...) are not reused. | 3 |
| 3 | Whole domains added that v1/v2 did not model: requests and intake, work orders (with clocks, permits, closeout and addenda), PM and scheduling, checklists and inspections, calibration, inventory, costing, purchasing and vendor invoices, refrigerant, reporting and KPIs, automation and webhooks, notifications and outboxes, mobile and sync. | 3.11 to 3.23 |
| 4 | Signatures: two physical carriers (`app.signature`, six subject types; `app.record_signature`, five subject kinds) under one set of rules (RS19-17). v2 had one Signature entity. | 3.7, 6.1 |
| 5 | Retention: 286 record types on 215 tables, all retention-governed. 61 default retention policies with no organization are seeded (8 platform defaults, 53 pack defaults). v2 and the Run 1 as-built list said none were seeded (RS19-13). | 4, 5 |
| 6 | Costing: the organization chooses average or FIFO costing through a dated, second-administrator-approved cutover (Run 16). v1/v2 and the Run 5 addendum said "moving average, no FIFO" (RS19-15). | 3.16, 6.2 |
| 7 | Qualifications: a qualification is not current on its ended date (Run 16 reading, which reverses the Run 13 "inclusive" reading). | 3.2 |
| 8 | Sandbox organizations exist (`org_kind` production or sandbox). | 2.2 |
| 9 | Offline work, device registry, quarantine and push registration are built (Run 8). v2 decision DE9 ("no offline use in the first release") no longer holds. | 3.23 |
| 10 | Sensitive attributes are listed from a query (32 columns), not by hand. | 7 |
| 11 | The v2 run plan (section 14.9) and the "planned, not built" labels are dropped. Real exclusions only are kept as open items. | 8 |

---

## 2. Conventions

### 2.1 Organization is the tenant
- An **Organization** is the customer that holds the licence. It is the unit of isolation, configuration, backup and export. There is no second tenant concept; business units, plants and branches are Sites of one Organization.
- Every tenant-owned table carries `org_id`. 323 of the 342 tables carry it: 318 as required, 5 as optional. The 5 optional ones are the four dual-scope tables (`app.notification_template`, `rules.retention_policy`, `rules.rule_set`, `rules.rule_value`), where a row without an organization is a platform or pack default and a row with one is the organization's own, plus the operator table `platform.backup_restore_record`.
- 19 tables carry no `org_id`. They are installation-level: the organization registry itself, the operator realm, the catalogs (permissions, packs, pack content versions, pack flag definitions, import templates, notification types, record types), the installation profile, upgrade records, provisioning templates and the platform job record. They are protected by grants, not by row-level security.
- Composite keys: 313 tables have the primary key (org_id, id). The exceptions are 25 tables keyed by id alone (the 19 installation-level tables, the 4 dual-scope tables, `platform.backup_restore_record` and `reporting.bi_login`), the 2 closure tables keyed by (org_id, ancestor, descendant), `audit.audit_event` keyed by (org_id, id, occurred_at) and `audit.audit_chain_head` keyed by org_id.
- Same-organization references: 966 of the 1,345 foreign keys are multi-column, and every one of them includes `org_id`, so a row can only point at a row of its own organization. Single-column references from tenant rows to tenant rows go only to the dual-scope tables (for example a retention stamp naming a default policy). See RF19-24 for the one gap this leaves.
- Row-level security is enabled and forced on all 323 tables that carry `org_id` (plus the 7 audit partitions). The usual policy compares `org_id` with the organization set for the transaction. A request with no resolvable organization is refused, never defaulted.

**Row-level security classes (base tables, 342):**

| Class | Meaning | Tables |
|---|---|---:|
| A | Tenant isolation policy only | 284 |
| A-bi | Tenant policy plus read by the BI reporting role | 10 |
| A-own | Tenant policy plus a narrow owner policy (audit guard, purge, resolve, stock balance) | 18 |
| B | Dual-scope: default rows without an organization plus organization rows | 4 |
| C1, C2, C3 | Tenant policy plus operator access (all, read), or operator only | 1, 2, 2 |
| P | Per-person (`app.person_preference`: organization and user) | 1 |
| R | Owner-only registry (`reporting.bi_login`) | 1 |
| N | No `org_id`; protected by grants | 19 |

The database has four product roles: the owner (migrations and SECURITY DEFINER functions), the application role, the operator role and a BI reporting role with per-organization BI logins (RS19-12). 16 SECURITY DEFINER functions exist, owned by the owner role; some resolve rows across organizations by design (anonymous intake links, request tokens) or purge working rows (RS19-11). The PDM v3 lists them.

### 2.2 Sandbox organizations
An Organization is either `production` or `sandbox` (`org_kind`). A sandbox may name its parent production organization (optional; when given it must be a production organization, `SandboxService.cs:80`) and carries a seed state (seeding, ready, resetting, reset_failed) and the time of its last reset. A CHECK keeps these columns empty on a production organization and stops a sandbox from naming itself as its parent. Sandboxes are operator-created; their mail, contact mail and push are suppressed in code (`OrgEnvironment.IsSandboxAsync` in Notifier, ContactMailer, MailSettingsService, PushDispatchJob). The webhook feed has no sandbox check (Run 6 addendum D19 said webhooks too; not built that way). A sandbox is an ordinary organization for isolation: it has its own `org_id`.

### 2.3 Identifiers
- Every `id` column (339 tables) is a UUID with a CHECK that it is version 7. Ids are assigned by the application, never by a column default, never edited and never reused. Two exceptions mint ids inside the database with `uuidv7()`: the stock balance trigger `app.tg_stock_balance_apply` and `reporting.register_bi_login`. For offline-ready tables the device may supply the id, so a record created without a connection keeps its identity once sent.
- The 3 tables without an `id` column are the two closure tables and `audit.audit_chain_head`.
- Business numbers (work order, PM, purchase order, receipt, transfer, count sheet ...) come from `app.numbering_sequence`: gap-tolerant, never duplicated, unique per organization.
- The `tg_immutable_keys` function guards 272 tables (271 through a trigger of that name, one through `tg_a_derived_validity_frozen`); it refuses a change of `id` or `org_id` (and on some tables of the parent keys). Tables without it use a write-once or frozen trigger instead; RF19-25 tracks the list.

### 2.4 No generic soft delete
- There is no `is_deleted` or `deleted_at` column anywhere (query returns no column of those names).
- Rows end by business lifecycle: a user is deactivated; an asset is retired or disposed; definitions are retired (`retired_at` on 28 tables), superseded (`superseded_at` on 12) or archived (`archived_at` on 1); links are ended; versions are superseded by a new version.
- `tg_reject_delete` on 206 tables refuses any delete. 41 tables carry the retention delete guard (40 through `rules.tg_guard_retention_delete`, `app.pack_record` through its own function), which refuses a delete inside the retention period or under a hold. The application role holds DELETE on 46 tables: 31 are guarded that way; 14 are tables a lifecycle may remove (sessions, closures, preferences, idempotency keys, outbox rows, SAML replay rows, password-reset requests, and configuration child rows: asset BOM lines, asset edit-restriction roles, business calendar days, class default fields, allowed parent location types); and `app.document_revision` holds the grant and the guard but `tg_reject_delete` stops every delete, so a revision is never deleted, not even by a purge (RF19-28, RS19-22; RS19-13).
- Some working rows (mobile refresh tokens, sync runs and state, push registrations, the anonymous request family) leave only through SECURITY DEFINER purge functions (section 4.3).

### 2.5 Standard stamps
- `created_at` and `created_by` on 338 tables; `updated_at` on 324 and `updated_by` on 323; `row_version` on 323. `row_version` increments on every change (by trigger on 293 tables; on `app.imported_history_row` the application increments it) and detects two people editing at once.
- The 19 tables without `row_version` are insert-only ledgers and the special audit and closure tables (the PDM v3 lists them).
- Offline-ready tables carry `client_time` (65 tables) and `device_id` (71 tables carry a `device_id` column, including device-registry children). The server time is the time of record; device time is evidence.

### 2.6 Time and the database clock
- Instants are stored in universal time and shown in the owning site's time zone. A site's zone is effective-dated (`app.site_timezone_history`), so earlier records keep the zone that was in force.
- Record times that matter for compliance are taken from the database clock, not from the device or the web server. For signatures a trigger refuses a `signed_at` more than 120 seconds from the database clock (`app.tg_signed_at_database_clock`, on both signature tables). The costing cutover `effective_at` and many `recorded_at` stamps are database-clock values.
- Where a record has both an occurred time (what the person says happened) and a recorded time (when the server received it), both are kept, with a late-entry flag and reason where the domain asks for one.

### 2.7 English and USD only
`platform.organization.default_language` must be `en` and `default_currency` must be `USD` (CHECK constraints). Money columns are named `*_usd` (32 columns); the work order closeout carries a `currency` column defaulting to `USD`. There is no translation table and no exchange rate.

### 2.8 Domains and table counts

| # | Domain | Tables | Registered tables | [OR] tables |
|---|---|---:|---:|---:|
| 3.1 | Platform and tenancy | 16 | 6 | 0 |
| 3.2 | Identity and access | 44 | 19 | 0 |
| 3.3 | Audit | 8 | 6 | 1 |
| 3.4 | Records, retention and holds | 11 | 7 | 1 |
| 3.5 | Configuration and rules | 9 | 1 | 1 |
| 3.6 | Packs and pack records | 24 | 16 | 1 |
| 3.7 | Signatures and certifications | 11 | 6 | 2 |
| 3.8 | Locations and sites | 10 | 4 | 2 |
| 3.9 | Assets, meters, documents, labels | 26 | 15 | 11 |
| 3.10 | Imports and files | 5 | 4 | 1 |
| 3.11 | Requests and intake | 11 | 4 | 10 |
| 3.12 | Work orders | 36 | 26 | 21 |
| 3.13 | PM and scheduling | 18 | 14 | 5 |
| 3.14 | Checklists and inspections | 11 | 6 | 4 |
| 3.15 | Calibration | 2 | 2 | 0 |
| 3.16 | Inventory, costing, purchasing, vendor invoices | 40 | 40 | 0 |
| 3.17 | Refrigerant | 6 | 6 | 0 |
| 3.18 | Food | 0 | 0 | 0 |
| 3.19 | Healthcare | 0 | 0 | 0 |
| 3.20 | Reporting and KPIs | 20 | 10 | 0 |
| 3.21 | Automation and webhooks | 10 | 6 | 0 |
| 3.22 | Notifications and outboxes | 8 | 2 | 1 |
| 3.23 | Mobile and sync | 10 | 9 | 1 |
| 3.24 | Collaboration | 6 | 6 | 3 |
| | **Total** | **342** | **215** | **65** |

"Registered tables" counts tables named by at least one record type (section 4). Food and Healthcare have no tables of their own: their records live in shared tables, mainly `app.pack_record`.

---

## 3. Domains

### 3.1 Platform and tenancy

**Purpose.** The installation-level registry of organizations and their lifecycle, the installation itself (profile, upgrades, backups, releases), and tenant-scoped records of unattended work. The operator console works here; tenant users see only their own organization.

**Main entities.**
- **Organization** (`platform.organization`): the tenant (section 2.1). Status provisioning, active, suspended, offboarding or offboarded; deployment mode; default time zone; English/USD fixed; production or sandbox (2.2). Has no `org_id` itself. The application role reads 10 of its columns by column grant. The identifier hash key (`identifier_hash_key`) is not readable by the application or operator roles (the operator role holds a column INSERT to set it) and is read only through the definer function `platform.org_identifier_hash_key()` (section 7).
- **Provisioning template** (`platform.provisioning_template`): a reusable starting configuration for a new organization. Never copies data from another organization.
- **Tenant lifecycle event** (`platform.tenant_lifecycle_event`): create, suspend, reactivate, offboard and purge steps of an organization. Operator only, insert-only, registered. Survives offboarding.
- **Support grant** (`platform.support_grant`): a time-limited, tenant-given permission for named operator staff to see tenant data. The access path (PLT-48) is not built and operator access is denied by default, but the application role holds INSERT and UPDATE on the table (RF19-13, RS19-7).
- **Tenant limit** and **tenant usage counter** (`platform.tenant_limit`, `platform.tenant_usage_counter`): configured limits and running counts per organization. The operator can change limits; the organization can read them.
- **Installation profile**, **upgrade record**, **backup and restore record** (`platform.installation_profile`, `platform.upgrade_record`, `platform.backup_restore_record`): facts about this installation. The backup and restore record is operator only.
- **Platform job record** (`platform.platform_job_record`) and **background job record** (`app.background_job_record`): monitors of unattended work, installation-wide and per organization. The tenant job record also holds the queued record-packet jobs (record type `record_packet`).
- **Onboarding progress** (`app.onboarding_progress`): one row per organization for the first-run checklist (chosen import kinds, skips, done).
- **Release record**, **install check result**, **clock check** (`app.release_record`, `app.install_check_result`, `app.clock_check`): the release the organization runs, the results of the install self-check against it, and periodic checks that the host clock and the database clock agree. All three are insert-only and registered.
- **Idempotency key** (`app.idempotency_key`): the stored answer to a client operation, unique per organization, principal and key, so a retried request returns the first answer. A working table; deletable.

**Rules that matter.**
- An organization is never deleted; offboarding leads to export, then keep or purge by contract and retention.
- Suspended means no sign-in and paused background work, with data intact.
- Platform tables are read by the application role only through the grants listed in RS19-7; the operator role works in the platform schema.

**Physical:** (16 tables) `platform.organization`, `platform.provisioning_template`, `platform.tenant_lifecycle_event`, `platform.support_grant`, `platform.tenant_limit`, `platform.tenant_usage_counter`, `platform.installation_profile`, `platform.upgrade_record`, `platform.backup_restore_record`, `platform.platform_job_record`, `app.onboarding_progress`, `app.release_record`, `app.install_check_result`, `app.clock_check`, `app.background_job_record`, `app.idempotency_key`.

### 3.2 Identity and access

**Purpose.** Who can sign in, how, and what they may do. Two sign-in realms are kept apart: operators (installation staff) and tenant users. Access is role-based and site-scoped. Qualifications and identity attestations feed signing and assignment checks.

**Main entities.**
- **Operator** (`platform.operator`) with its **credential**, **MFA factor**, **recovery code**, **session** and **password-reset request**: the operator realm. No `org_id`; operators have no tenant data access by default. Operators are deactivated, never deleted.
- **Permission** (`platform.permission`): the catalog of permission verbs per area (for example work orders, records, retention, refrigerant, food). Read-only for the application.
- **User** (`app.app_user`): a person who signs in to one organization. Deactivated, never deleted; registered.
- **Credential**, **MFA factor**, **passkey**, **recovery code** (`app.credential`, `app.mfa_factor`, `app.passkey`, `app.recovery_code`): the user's password verifier, second factors (TOTP secrets encrypted), passkeys and one-time recovery codes.
- **Session** (`app.session`): a signed-in session (web or mobile bearer). Holds token hashes only. Stamps the first signing of the session once.
- **Invitation** and **password reset request** (`app.invitation`, `app.password_reset_request`): one-time links, stored as token hashes.
- **Badge token** (`app.badge_token`): a badge plus PIN for sign-in on shared devices; the PIN is stored as a verifier, and failed attempts lock the badge.
- **API key** and **service account** (`app.api_key`, `app.service_account`): keys for machine access, stored as a prefix and a hash, with scopes and an expiry; revoked, not deleted.
- **Identity provider**, **external identity link**, **SAML assertion seen** (`app.identity_provider`, `app.external_identity_link`, `app.saml_assertion_seen`): OIDC and SAML single sign-on, the link of a user to an outside subject, and replay protection for SAML assertions and requests (RS19-14).
- **Role**, **role permission**, **role assignment** (`app.role`, `app.role_permission`, `app.role_assignment`): roles (including pack role templates), their verbs, and dated, site-scoped grants to users.
- **Team**, **team member**, **team role assignment** (`app.team`, `app.team_member`, `app.team_role_assignment`): teams as assignees and as holders of dated, site-scoped roles that members hold while their membership is live.
- **Site scope** and **site scope site** (`app.site_scope`, `app.site_scope_site`): a named set of sites that a grant covers.
- **Delegation** (`app.delegation`): an approver names a delegate for a period.
- **IP allow entry** (`app.ip_allow_entry`): allowed address ranges for the organization, a team or a user.
- **Visibility rule** (`app.visibility_rule`): hides a record type or a field from a role. A hidden record answers "not found".
- **External account** (`app.external_account`): an expiring sign-only or read-only (`external_read`) account for outside signers and auditors, scoped by sites, record types and dates. The expiry is required; an extension is an audited act.
- **Qualification type**, **qualification**, **qualification status history** (`app.qualification_type`, `app.qualification`, `app.qualification_status_history`): a person's training or licence, with status valid, expired, revoked or suspended, issue, expiry and ended dates, and an insert-only history of each status act.
- **Qualification requirement** (`app.qualification_requirement`): the qualification types an asset class, work order template, checklist template, permit template or record type needs, with "warn" or "block" and optional any-of groups.
- **Procedure authorization** (`app.procedure_authorization`): a person's authorization for a named procedure, effective-dated.
- **User identity attestation** (`app.user_identity_attestation`): the recorded check of a person's identity before that person may sign regulated records; revoked, not deleted.
- **Credential reset request**, **signing lock**, **credential check** (`app.credential_reset_request`, `app.signing_lock`, `app.credential_check`): Part 11 controls added in Run 15. A second administrator acts on another person's credential; signing is locked after repeated failures; signers are periodically checked to still hold their authenticator.
- **Person preference** and **user grid preference** (`app.person_preference`, `app.user_grid_preference`): per-person interface settings. Person preferences are visible only to the person (class P) and are left out of the tenant export.

**Rules that matter.**
- A qualification is current on a day only when the day is before its ended date and not after its expiry date: on the ended date itself it is no longer held (Run 16, `QualificationEndedRule.cs`; this reverses the Run 13 "inclusive" reading). Status suspended and revoked are never held, nor is a stored status expired.
- Secrets are stored as verifiers, hashes or ciphertext only (section 7).
- External-account MFA is a code rule, not a database rule (RS19-14).
- Users, roles, role assignments, qualifications, site scopes, badge tokens and API keys are registered record types; the ones the application may delete are guarded by the retention delete trigger.
- The token-in-path invitation and password-reset routes are deprecated and stop with a 410 answer after 2027-05-01 (RS19-9, RF19-16). This is an API fact; the tables store token hashes either way.

**Physical:** (44 tables) `platform.operator`, `platform.operator_credential`, `platform.operator_mfa_factor`, `platform.operator_password_reset_request`, `platform.operator_recovery_code`, `platform.operator_session`, `platform.permission`, `app.app_user`, `app.credential`, `app.mfa_factor`, `app.passkey`, `app.recovery_code`, `app.session`, `app.invitation`, `app.password_reset_request`, `app.badge_token`, `app.api_key`, `app.service_account`, `app.identity_provider`, `app.external_identity_link`, `app.saml_assertion_seen`, `app.role`, `app.role_permission`, `app.role_assignment`, `app.team`, `app.team_member`, `app.team_role_assignment`, `app.site_scope`, `app.site_scope_site`, `app.delegation`, `app.ip_allow_entry`, `app.external_account`, `app.qualification`, `app.qualification_type`, `app.qualification_requirement`, `app.qualification_status_history`, `app.procedure_authorization`, `app.user_identity_attestation`, `app.credential_reset_request`, `app.signing_lock`, `app.credential_check`, `app.visibility_rule`, `app.person_preference`, `app.user_grid_preference`.

### 3.3 Audit

**Purpose.** One tamper-evident record of every meaningful change and every sensitive read or export, per organization. It is evidence: an auditor relies on it, so it is insert-only where the database can make it so.

**Main entities.**
- **Audit event** (`audit.audit_event`): one row per change, sign-in event or audited read. Partitioned by month (7 partitions in the Run 19 database, including a default partition). Each organization has its own hash chain: a row carries the hash of the previous row and its own hash. Carries reserved provenance fields for AI output and an echo of a signature (signer, meaning, time, record-version hash); the signature itself lives in the signature tables (3.7).
- **Audit chain head** (`audit.audit_chain_head`): one row per organization with the last sequence and hash, advanced on each append.
- **Audit chain seal** and **audit chain verification** (`audit.audit_chain_seal`, `audit.audit_chain_verification`): periodic seals of the chain head and the results of chain verification runs. Insert-only.
- **Export manifest** (`audit.export_manifest`): one row per export, with scope, requester, row counts and file hashes. Registered and purge-supported.
- **Export protection** (`app.export_protection`): how a protected export file was sealed (algorithm, key derivation, MAC, manifest hash, key source). No key is stored. The offline decrypt procedure document is owed (RF19-2, RS19-1).
- **Operator action log** (`platform.operator_action_log`): operator console actions. No `org_id`; insert-only; registered.
- **Configuration change** (`app.configuration_change`): an administrator-visible change-log line that points at the field-level audit event. Insert-only.

**Rules that matter.**
- `audit.audit_event`, `audit_chain_seal` and `audit_chain_verification` are insert-only for the application role, and update and delete are refused by trigger for every role. On `audit.audit_event` and its partitions an owner policy (`ww_owner_guard`) also refuses owner writes.
- The chain head is updated by the application role on append (column UPDATE on last sequence, last hash and updated time). Tampering with it is detected by seals and audit verification, not prevented by a database rule (RF19-3, RS19-2).
- The export manifest is not frozen after completion: the application role holds UPDATE, and DELETE under the retention guard (RF19-4, RS19-3).
- Audit rows that landed in the default partition are moved into month partitions by a tools verb that detaches and re-attaches partitions, so the append-only guards are never lifted (Run 18).

**Physical:** (8 tables) `audit.audit_event`, `audit.audit_chain_head`, `audit.audit_chain_seal`, `audit.audit_chain_verification`, `audit.export_manifest`, `platform.operator_action_log`, `app.configuration_change`, `app.export_protection`.

### 3.4 Records, retention and holds

**Purpose.** Which kinds of record exist, how long each is kept, what starts its clock, and what stops anything from being removed. The retention engine is generic: a record type names its table, and the guard trigger and purge job work from that register.

**Main entities.**
- **Record type** (`rules.record_type`): the register of record kinds (286 rows). Each names its table, its owning module, whether it is regulated, whether purge is supported, its pack (if any), its status list, field schema and layouts for pack record types, its signature level, and whether reads are audited. Installation-level (no `org_id`).
- **Retention policy** (`rules.retention_policy`): a period (value and unit), basis (regulation or company policy), the event that starts the clock, citation, effective dates and version. Dual-scope: rows without an organization are platform or pack defaults (61 seeded, section 5); rows with one are the organization's own. Anchors can be the record's own event, an event of a linked record, or the later of two. Insert-only: a change is a new version.
- **Retention stamp** and **retention anchor stamp** (`rules.retention_stamp`, `rules.retention_anchor_stamp`): the retain-until date placed on a record when its clock starts, and a second slot for record types that need two clocks (Run 13 Fleet). A later shorter rule cannot shrink a stamp.
- **Retention acknowledgment** (`rules.retention_acknowledgment`): the recorded acknowledgment, with reason, of an organization period shorter than a source floor. It applies forward only.
- **Legal hold** (`rules.legal_hold`): stops purge of the records it reaches until released.
- **Purge policy** and **purge record** (`rules.purge_policy`, `rules.purge_record`): what may be purged and the insert-only record of each purge, with a manifest hash.
- **Record tombstone** (`app.record_tombstone`): tells offline devices that a row was removed. Insert-only.
- **Hold** (`app.hold`) and **hold acknowledgment** (`app.hold_acknowledgment`): an operational hold (out of service) on an asset or a location, from a manual action, an inspection, a work order, a request or a defect report. State active, then restored awaiting sign-off, then cleared; clearing may need a certification (3.7). People acknowledge holds. A hold freezes once cleared. This is not a legal hold.

**Rules that matter.**
- Every registered record type is retention-governed: a user cannot delete it inside its period, and a legal hold reaches it.
- Two purge paths exist: the application role deletes under the retention guard trigger on guarded tables, and SECURITY DEFINER functions purge the anonymous request family and the mobile and push working rows (section 4.3, RS19-13).
- No check ties a stamp's or an acknowledgment's policy to the same organization; row-level security limits what is visible (RF19-24).

**Physical:** (11 tables) `rules.record_type`, `rules.retention_policy`, `rules.retention_stamp`, `rules.retention_anchor_stamp`, `rules.retention_acknowledgment`, `rules.legal_hold`, `rules.purge_policy`, `rules.purge_record`, `app.record_tombstone`, `app.hold`, `app.hold_acknowledgment`.

### 3.5 Configuration and rules

**Purpose.** Organization settings that change behaviour without code: rule values with platform defaults, configurable lists, custom fields and numbering.

**Main entities.**
- **Rule set** and **rule value** (`rules.rule_set`, `rules.rule_value`): versioned groups of setting values. Dual-scope: platform defaults have no organization; an organization's own set overrides them. A changed value is a new row; a published set freezes. Many settings that need a second administrator's approval (for example the costing method) are carried as a draft rule set.
- **Tenant configuration** (`app.tenant_configuration`): one row of organization-wide settings, including the organization's own mail server settings (the mail secret is encrypted, section 7).
- **Configuration list** and **list value** (`app.config_list`, `app.config_list_value`): the organization's lists (work order type, priority, failure categories, leave type, PPE items, reasons, units and so on). Codes are immutable; values are deactivated, not deleted.
- **Custom field definition**, **custom field value**, **custom field type requirement** (`app.custom_field_definition`, `app.custom_field_value`, `app.custom_field_type_requirement`): organization-defined fields, their values on records, and the work order types that require a field at create, start or closeout. A value is sealed with its record and is registered.
- **Numbering sequence** (`app.numbering_sequence`): configurable numbers per kind.

**Rules that matter.**
- Platform defaults are read, never edited, by the organization; an override is a new organization row.
- Configuration changes are audited and appear in the configuration change log (3.3).

**Physical:** (9 tables) `rules.rule_set`, `rules.rule_value`, `app.tenant_configuration`, `app.config_list`, `app.config_list_value`, `app.custom_field_definition`, `app.custom_field_value`, `app.custom_field_type_requirement`, `app.numbering_sequence`.

### 3.6 Packs and pack records

**Purpose.** Industry packs (safety, fleet, healthcare, HVAC and refrigerant, regulated records, food) are content, not code: each pack registers record types, flags, attributes, settings, clocks and calculations as data on shared tables. This domain holds the pack catalog, the generic pack record, and the shared engines packs use: calculations, review tasks, timed entries and derived validity.

**Main entities.**
- **Pack**, **pack content version**, **pack flag definition** (`platform.pack`, `platform.pack_content_version`, `platform.pack_flag_definition`): the installation's pack catalog (21 pack rows including `core` and a test pack), each loaded content version (12), and flag definitions. Content is loaded by the tools host as owner; the version the loader keys on is the content version (RF19-27).
- **Pack switch** (`app.pack_switch`): a pack on or off for the organization or one site. A change closes the old row and inserts a new one. Switching off is blocked while open regulated items exist.
- **Pack record** (`app.pack_record`): one record of a registered pack type at a site (65 record types use this table). Holds the field values, status from the type's status list, occurred and recorded times, a late flag and reason, a location, a write-once source reference (for example an exceedance raised by a calculation) and a lock once the final signature slot is signed. A closed record never changes its fields; a closed regulated record never changes at all.
- **Pack record entry** (`app.pack_record_entry`): repeating rows of a pack record (isolation points, devices, steps, deviations). Fields never change after insert; only the entry status moves.
- **Pack record link** (`app.pack_record_link`): a pack record names another record (work order, asset, permit, document, revision, pack record, inspection, incident, review task, calibration step). Ended, not deleted.
- **Pack record addendum** (`app.pack_record_addendum`): a dated correction of a record (field change, note, calculation recompute). Insert-only, and may itself be signed.
- **Pack site setting** (`app.pack_site_setting`): a protected pack setting for the organization or a site from a date, drafted by one person and approved by a second administrator.
- **Pack transaction type** (`app.pack_transaction_type`): a pack's named stock movement mapped onto a built-in base kind.
- **Asset pack flag**, **location pack flag** (`app.asset_pack_flag`, `app.location_pack_flag`): pack flags on assets, locations or storerooms; cleared, not deleted.
- **Attribute definition** and **attribute value history** (`app.attribute_definition`, `app.attribute_value_history`): pack-defined attributes of assets and locations, with effective-dated values. A correction keeps the wrong value and states a reason. Protected attributes are set only by a person.
- **Derived validity** (`app.derived_validity`): a "valid through" date derived from a record by a named rule (for example the next inspection due), superseded by newer derivations.
- **Packet required item** (`app.packet_required_item`): the items a record packet must contain for a record type, from pack content.
- **Timed entry plan** and **record timed entry** (`app.timed_entry_plan`, `app.record_timed_entry`): a plan of entries at an interval (fire watch, readings) on a work order or pack record, and each entry with its due time, occurred and recorded times and timeliness. Entries are insert-only; corrections are addenda.
- **Review task** and **review task template** (`app.review_task`, `app.review_task_template`): a review on one subject or batch, with an assignee role, a due clock and settings for signature and justification. Some reviews complete from a signed pack record (Run 15).
- **Calculation parameter set**, **calculation run**, **recompute request**, **self-test run** (`app.calc_parameter_set`, `app.calc_run`, `app.calc_recompute_request`, `app.calc_selftest_run`): the calculation registry. A parameter set is approved and versioned with a citation. A run stores inputs, results, their hashes and the prior runs it used; it is insert-only, and a correction is a new run that supersedes the old one. Recompute requests queue late inputs. Self-test runs record the shipped test vectors run against every calculation.

**Rules that matter.**
- Only a person creates, ends, signs or closes a regulated record; automation rules and AI output cannot (Run 12 and 13b rulings, code rules plus the human-only signature CHECK in 3.7).
- Pack records, entries, addenda, calculation runs and self-test runs are registered; pack record types are listed in section 4.
- Decimals in calculations are exact; a calculation never reads the server receipt time where the domain uses the occurred time.

**Physical:** (24 tables) `platform.pack`, `platform.pack_content_version`, `platform.pack_flag_definition`, `app.pack_switch`, `app.pack_record`, `app.pack_record_entry`, `app.pack_record_link`, `app.pack_record_addendum`, `app.pack_site_setting`, `app.pack_transaction_type`, `app.asset_pack_flag`, `app.location_pack_flag`, `app.attribute_definition`, `app.attribute_value_history`, `app.derived_validity`, `app.packet_required_item`, `app.timed_entry_plan`, `app.record_timed_entry`, `app.review_task`, `app.review_task_template`, `app.calc_parameter_set`, `app.calc_run`, `app.calc_recompute_request`, `app.calc_selftest_run`.

### 3.7 Signatures and certifications

**Purpose.** Who signed what, with what meaning, by what method and at what time, with the exact content signed. Two physical tables carry signatures under one set of rules (section 6.1). Certifications, signature slots and per-type signature levels define what must be signed and by whom.

**Main entities.**
- **Signature** (`app.signature`): a signature on work-order-side subjects: the work order, a step, an inspection record, a closeout, an approval round or an addendum (six subject types). Names the work order, the signer, the signer's role and name at signing, the meaning, the level and method, the record version and its hash. State signed or superseded; only the supersede columns may change, and not once the work order is closed.
- **Signature content** (`app.signature_content`): the canonical signed content of a work-order signature, versioned. Insert-only.
- **Record signature** (`app.record_signature`): a signature on a pack record, a certification, a work order permit, a document revision or a pack record addendum (five subject kinds). Carries the signed content itself, the slot, any override reason and whether it was captured offline. Insert-only; never changed.
- **Signature slot rule** and **record slot assignment** (`app.signature_slot_rule`, `app.record_slot_assignment`): the slots a record type needs (meaning, signer role, required or not, minimum signers, separation sets such as "performed the repair", identity attestation, sign-only expiry, effective dates), and a named person assigned to a slot. Write-once, then frozen.
- **Record type signature level** and **record type step-up setting** (`app.record_type_signature_level`, `app.record_type_step_up_setting`): per organization and record type, the level (simple or Part 11) from a date, and the step-up mode for re-authentication. A stricter level is in force at once; a lower one needs a different administrator's approval.
- **Signature verification run** (`app.signature_verification_run`): a run of the integrity check over both signature stores of one organization. Insert-only.
- **Certification** (`app.certification`): a person's certification of an asset, pack record, work order, location or hold, with outcome and reason; superseded by a later certification, never edited. Insert-only.
- **Status clearance rule** (`app.status_clearance_rule`): which certification is needed before a record type may enter a status (for example clearing a hold).
- **Policy acknowledgment** (`app.policy_acknowledgment`): insert-only evidence that a person accepted one approved revision of the written e-signature policy (Run 15).

**Rules that matter.**
- Only a person signs. `app.signature` and `app.certification` require `signer_actor_kind = 'person'`; `app.record_signature` requires `actor_kind = 'human'`. Two words for the same rule (RF19-18).
- `signed_at` must be the database clock within 120 seconds (both signature tables).
- Part 11 level requires a credential and a second factor (on record signatures also "credential in session"); an offline device PIN signature is allowed only at the simple level.
- A signature is never altered. A wrong signature is superseded (work-order side) or followed by an addendum that is itself signed (record side).

**Physical:** (11 tables) `app.signature`, `app.signature_content`, `app.record_signature`, `app.signature_slot_rule`, `app.record_slot_assignment`, `app.record_type_signature_level`, `app.record_type_step_up_setting`, `app.signature_verification_run`, `app.certification`, `app.status_clearance_rule`, `app.policy_acknowledgment`.

### 3.8 Locations and sites

**Purpose.** Where things are. A Site is a physical place the organization maintains and the root of its location tree; it is also the unit for permissions, calendars and time zones.

**Main entities.**
- **Site** (`app.site`): name, address, optional coordinates, time zone, contact, active or closed. Never deleted. Readable by the BI role.
- **Site time zone history** (`app.site_timezone_history`): the zone in force at a site from an instant on. Insert-only.
- **Location node** (`app.location_node`): a node of the tree (building, floor, room, area, line ...); the site is its root node. [OR].
- **Location node type** and **allowed parent** (`app.location_node_type`, `app.location_node_type_allowed_parent`): the organization's node types and which type may sit under which.
- **Location closure** (`app.location_closure`): the ancestor-descendant table of the tree, kept in the same transaction as every parent change.
- **Location move** (`app.location_move`): the record of a node moving to a new parent. Insert-only; registered.
- **Business calendar**, **calendar day**, **calendar exception** (`app.business_calendar`, `app.business_calendar_day`, `app.business_calendar_exception`): working hours per weekday and dated exceptions (closed or extra working day) of a site, used for due dates and working-day clocks. The exception table is `business_calendar_exception`; there is no `calendar_exception` table (Run 4 addendum named it wrongly).

**Rules that matter.**
- A site without a time zone is refused; a site is never a child; closing a site does not delete its locations or assets.
- Calendar times are read in the site's zone.

**Physical:** (10 tables) `app.site`, `app.site_timezone_history`, `app.location_node`, `app.location_node_type`, `app.location_node_type_allowed_parent`, `app.location_closure`, `app.location_move`, `app.business_calendar`, `app.business_calendar_day`, `app.business_calendar_exception`.

### 3.9 Assets, meters, documents, labels

**Purpose.** The equipment register and what hangs off it: classes, hierarchy, status history, meters, warranties, documents and labels.

**Main entities.**
- **Asset** (`app.asset`): a piece of equipment, from system to component. Status in service, out of service, standby, mothballed, retired or disposed; retired or disposed sets the retired stamp. Never deleted. Located at a location node; may have a parent asset. [OR]; readable by the BI role.
- **Asset class**, **class default field** (`app.asset_class`, `app.class_default_field`): categories of equipment with default or required fields, naming conventions and criticality. Pack classes are tagged with their pack.
- **Asset closure** (`app.asset_closure`): the ancestor-descendant table of the equipment tree.
- **Criticality scale** and **level** (`app.criticality_scale`, `app.criticality_level`): the organization's criticality ranking.
- **Asset status event** (`app.asset_status_event`): every status change, with source (manual, work order, calibration, hold ...). Insert-only. Downtime is derived from these events, not stored.
- **Asset tag history**, **asset transfer**, **asset coupling** (`app.asset_tag_history`, `app.asset_transfer`, `app.asset_coupling`): tag changes, transfers between sites (frozen when completed), and time-bounded couplings of assets (for example a trailer to a tractor) that cannot overlap.
- **Asset disposal decision** (`app.asset_disposal_decision`): a person's recorded decision about one blocker (open regulated clock, out-of-service episode or order) before an asset is disposed. Insert-only.
- **Asset edit restriction** and **restriction role** (`app.asset_edit_restriction`, `app.asset_edit_restriction_role`): limits editing of selected assets to named roles.
- **Asset BOM line** (`app.asset_bom_line`): a spare part expected for an asset.
- **Meter**, **meter epoch**, **meter reading** (`app.meter`, `app.meter_epoch`, `app.meter_reading`): counters on assets, epochs for rollover or replacement, and readings. Readings are insert-only; the unit of a meter is frozen once used.
- **Warranty** and **warranty document** (`app.warranty`, `app.warranty_document`): coverage on an asset; status is derived from the dates.
- **Document**, **document revision**, **document link**, **document pin**, **controlled document** (`app.document`, `app.document_revision`, `app.document_link`, `app.document_pin`, `app.controlled_document`): documents with immutable revisions (a correction is a new revision; only the superseded stamp may change), links to assets, locations and other targets, a pin of the revision in force on a work order, and controlled documents with an owner, review interval and review due date. Energy control procedures are document revisions with their own record type.
- **Label format** and **label print record** (`app.label_format`, `app.label_print_record`): label layouts and an insert-only record of each print run. Label prints are purge-supported.

**Rules that matter.**
- An asset cannot be retired or disposed while a child asset is still active (database trigger), nor retired or transferred while checked out (3.24); disposal needs each blocker decided.
- Document revisions are never edited.

**Physical:** (26 tables) `app.asset`, `app.asset_class`, `app.asset_closure`, `app.asset_coupling`, `app.asset_disposal_decision`, `app.asset_edit_restriction`, `app.asset_edit_restriction_role`, `app.asset_status_event`, `app.asset_tag_history`, `app.asset_transfer`, `app.asset_bom_line`, `app.class_default_field`, `app.criticality_scale`, `app.criticality_level`, `app.meter`, `app.meter_epoch`, `app.meter_reading`, `app.warranty`, `app.warranty_document`, `app.document`, `app.document_revision`, `app.document_link`, `app.document_pin`, `app.controlled_document`, `app.label_format`, `app.label_print_record`.

### 3.10 Imports and files

**Purpose.** Bulk loading from spreadsheets and storage of every uploaded file.

**Main entities.**
- **Import template** (`platform.import_template`): the installation's import kinds (15 target kinds, from asset classes to refrigerant history and food outside records).
- **Import batch** and **import row result** (`app.import_batch`, `app.import_row_result`): one upload with its file hash and column map (immutable once set), and the per-row outcome. Both are registered and purge-supported.
- **PM import batch** (`app.pm_import_batch`): a preview-then-commit import of PM schedules. Stores the report, not the file.
- **File object** (`app.file_object`): every stored file: name, type, size, hash, scan status and a storage key that begins with the organization id (CHECK), the same for local disk, Azure Blob and S3. A file held by the malware scan is not served.

**Rules that matter.**
- Imports never set protected flags or regulated values; a person does (Run 14 RR2 refusal pattern).
- Imported refrigerant history lands in staging (3.17), not in the transaction ledger.

**Physical:** (5 tables) `platform.import_template`, `app.import_batch`, `app.import_row_result`, `app.pm_import_batch`, `app.file_object`.

### 3.11 Requests and intake

**Purpose.** How work is asked for: by signed-in users and by anonymous people through a site's public link or QR code, then reviewed and converted to work orders, incidents or pack records.

**Main entities.**
- **Work request** (`app.work_request`): the request. Status covers awaiting confirmation, held, new, in review, needs information, pending second review, converted, declined, duplicate, spam, withdrawn, converted to incident and converted to record. The submitted snapshot is frozen. A submission token hash and a source address hash are stored, never the plain values. [OR].
- **Request contact** (`app.request_contact`): the anonymous requester of one request (name, email, optional phone), with confirmation and status tokens stored as hashes.
- **Request attachment** and **request status history** (`app.request_attachment`, `app.request_status_history`): files on a request and one insert-only row per transition.
- **Request category** and **category version** (`app.request_category`, `app.request_category_version`): categories with versioned forms (insert-only versions). A life-safety category can set the safety flag (Run 13b).
- **Routing rule** and **site queue** (`app.request_routing_rule`, `app.request_site_queue`): route by category or location to a team; the default queue of a site.
- **Intake link**, **intake link QR once**, **intake reviewer** (`app.intake_link`, `app.intake_link_qr_once`, `app.intake_reviewer`): a public reporting link of one site, stored as a token hash unique across organizations; the sealed token of a just-created link, kept for 10 minutes for one QR take; and the link's reviewers.

**Rules that matter.**
- Anonymous submissions are resolved across organizations only through SECURITY DEFINER functions that return one link or request (RS19-11).
- The anonymous request family (request, contact, attachments, status history, contact mail) is purge-supported; spam requests have a 30-day platform default (section 5).
- A QR take on an API copy with a different key ring fails and uses up the token (RF19-10, RS19-20).

**Physical:** (11 tables) `app.work_request`, `app.request_attachment`, `app.request_category`, `app.request_category_version`, `app.request_contact`, `app.request_routing_rule`, `app.request_site_queue`, `app.request_status_history`, `app.intake_link`, `app.intake_link_qr_once`, `app.intake_reviewer`.

### 3.12 Work orders

**Purpose.** The unit of maintenance work, from draft to closed, with its assets, steps, people, time, parts, costs, safety, permits, clocks, approvals, closeout and corrections after sealing.

**Main entities.**
- **Work order** (`app.work_order`): the order header. Status draft, pending approval, approved, planned, scheduled, in progress, on hold, completed, closed, cancelled or declined; a closeout level copied from its type at creation; number unique per organization; optional request, PM schedule and cycle. A closed order is sealed (whole-row compare). [OR]; readable by the BI role.
- **Work order asset** (`app.work_order_asset`): one line per asset on the order.
- **Work order step** (`app.work_order_step`): a full snapshot of the checklist step definition copied at creation, plus the result. The snapshot never changes.
- **Assignment**, **attachment**, **origin step** (`app.work_order_assignment`, `app.work_order_attachment`, `app.work_order_origin_step`): assignees (a person or a team), files, and the failed step a follow-up order came from.
- **Approval** (`app.work_order_approval`): one approval round with its state; the decider is recorded and signs (3.7).
- **Status event** (`app.work_order_status_event`): one insert-only row per transition with occurred and recorded time, late entry, reason and actor.
- **Time entry**, **time entry correction**, **labor rate** (`app.time_entry`, `app.time_entry_correction`, `app.labor_rate`): a person's time on an order with a rate snapshot in USD; insert-only correction requests and corrections; rates per role from a date (a wrong rate is deactivated and entered again).
- **Part line** and **other cost** (`app.work_order_part_line`, `app.work_order_other_cost`): parts used (a missing cost is "not available", never 0) and other costs in USD. Inventory issues post to the stock ledger (3.16).
- **Safety item** and **safety acknowledgment** (`app.work_order_safety_item`, `app.work_order_safety_ack`): the safety panel copied from the template (hazards, PPE, permits, pinned lockout procedure revisions) and the technician's insert-only acknowledgment with a snapshot of what was acknowledged.
- **Closeout** (`app.work_order_closeout`): one row per completion round, at the order's closeout level (routine, breakdown, safety critical, regulated inspection), with failure codes and costs. Frozen after completion.
- **Addendum** and **correction request** (`app.work_order_addendum`, `app.work_order_correction_request`): a dated, numbered correction of a sealed order, and an "ask for a fix" on a sealed order. Both frozen once decided.
- **Template**, **type setting**, **priority setting**, **status setting** (`app.work_order_template`, `app.work_order_type_setting`, `app.work_order_priority_setting`, `app.work_order_status_setting`): prefill templates and the organization's settings per type (closeout level, verification, approval, regulated, required qualifications), per priority (response target, clock basis, breach action) and per status label.
- **Failure code** (`app.failure_code`): failure lists by kind (observed failure, cause, mechanism, component, detection, remedy), generic or per asset class.
- **Clock template**, **clock template version** (`app.clock_template`, `app.clock_template_version`): deadline rules (duration, fixed date, capped, working days; hours too) with immutable versions. Pack clocks are regulated; a strict "more than" breach flag exists per template (Run 13b).
- **Clock** (`app.work_order_clock`): a deadline clock on a subject. Despite its name it is generic since Run 9: the subject is a work order, a calculation run, a review task, an asset, a location or a permit. Carries due time, pause state and the content version it started under.
- **Clock pause**, **extension**, **correction**, **version change** (`app.work_order_clock_pause`, `app.work_order_clock_extension`, `app.work_order_clock_correction`, `app.work_order_clock_version_change`): one row per pause; extension requests decided by another person; corrections of a wrong start with the re-computed due date; and a proposed move to another template version, decided by another person.
- **Clock event cursor** (`app.clock_event_cursor`): the event starter's read position (working row).
- **Permit template**, **permit template version**, **work order permit**, **permit field entry**, **permit link** (`app.permit_template`, `app.permit_template_version`, `app.work_order_permit`, `app.permit_field_entry`, `app.permit_link`): permit definitions (legally required hard stop or internal) with immutable versions; the issued permit (number, issued and expiry times, status pending, current, expired or cancelled); append-only post-sign values (test results, entrants, work ended); and links of a permit to work orders and other permits. Permits may stand off a work order since Run 9.

**Rules that matter.**
- A closed order and its children never change; corrections are addenda (signed where required).
- Cost visibility needs a separate permission; closed order costs are never altered.
- A regulated PM's order keeps its regulated clock; a clock is never moved without an approved version change by another person.

**Physical:** (36 tables) `app.work_order`, `app.work_order_addendum`, `app.work_order_approval`, `app.work_order_asset`, `app.work_order_assignment`, `app.work_order_attachment`, `app.work_order_closeout`, `app.work_order_correction_request`, `app.work_order_origin_step`, `app.work_order_other_cost`, `app.work_order_part_line`, `app.work_order_priority_setting`, `app.work_order_safety_ack`, `app.work_order_safety_item`, `app.work_order_status_event`, `app.work_order_status_setting`, `app.work_order_step`, `app.work_order_template`, `app.work_order_type_setting`, `app.time_entry`, `app.time_entry_correction`, `app.labor_rate`, `app.failure_code`, `app.clock_template`, `app.clock_template_version`, `app.clock_event_cursor`, `app.work_order_clock`, `app.work_order_clock_correction`, `app.work_order_clock_extension`, `app.work_order_clock_pause`, `app.work_order_clock_version_change`, `app.permit_template`, `app.permit_template_version`, `app.work_order_permit`, `app.permit_field_entry`, `app.permit_link`.

### 3.13 PM and scheduling

**Purpose.** Preventive maintenance definitions and their generation into work orders, plus the planning board: people's availability, schedule changes, frozen weeks and reminders.

**Main entities.**
- **PM schedule** and **PM schedule version** (`app.pm_schedule`, `app.pm_schedule_version`): the PM definition (number, kind, regulated flag, hard maximum interval, citation and interval effective date for regulated PMs, job plan, lead time, season) and one immutable snapshot per version.
- **PM change proposal** (`app.pm_change_proposal`): a proposed change with before and after snapshots, decided by someone other than the proposer.
- **PM trigger** and **PM target** (`app.pm_trigger`, `app.pm_target`): calendar, meter or event triggers, and the assets, asset classes or locations a schedule covers per site. Removed, not deleted.
- **PM instance** and **instance meter** (`app.pm_instance`, `app.pm_instance_meter`): one instance per target asset with its due state, and the meter state of each meter trigger.
- **PM cycle** (`app.pm_cycle`): one row per instance per cycle, with an idempotent cycle key, generated in the same transaction as the work order. Outcomes open, completed, skipped, cancelled, consolidated, suppressed, missed or suspended-excluded; frozen once final. Readable by the BI role.
- **PM part line** (`app.pm_part_line`) and **PM KPI definition** (`app.pm_kpi_definition`): parts planned per PM, and versioned counting rules for PM compliance (grace days, excluded outcomes).
- **PM source cursor** and **PM worker heartbeat** (`app.pm_source_cursor`, `app.pm_worker_heartbeat`): working rows of the generator.
- **Reminder log** (`app.reminder_log`): the claim-send-record row of the one reminder service, de-duplicated per item, threshold, date and recipient.
- **Person availability** (`app.person_availability`): working hours and leave per person, in site-local times.
- **Schedule change**, **schedule freeze**, **freeze item**, **site freeze rule** (`app.schedule_change`, `app.schedule_freeze`, `app.schedule_freeze_item`, `app.site_freeze_rule`): an insert-only log of schedule moves (moved or refused), a frozen week per site with its snapshot, and whether a site uses frozen weeks.

**Rules that matter.**
- A regulated PM never consolidates and generates missed cycles as overdue at once; missed cycles are never skipped silently.
- A calibration-kind PM completes from the signed calibration record (Run 15).
- PM compliance figures follow the versioned PM KPI definition in force.

**Physical:** (18 tables) `app.pm_schedule`, `app.pm_schedule_version`, `app.pm_change_proposal`, `app.pm_trigger`, `app.pm_target`, `app.pm_instance`, `app.pm_instance_meter`, `app.pm_cycle`, `app.pm_part_line`, `app.pm_kpi_definition`, `app.pm_source_cursor`, `app.pm_worker_heartbeat`, `app.reminder_log`, `app.schedule_change`, `app.schedule_freeze`, `app.schedule_freeze_item`, `app.site_freeze_rule`, `app.person_availability`.

### 3.14 Checklists and inspections

**Purpose.** Reusable checklists and the inspection tracker: periodic and pre-use inspections, their recorded results and readings.

**Main entities.**
- **Checklist template** and **template version** (`app.checklist_template`, `app.checklist_template_version`): a checklist or inspection template with versions (draft, published, superseded, abandoned). A published version is frozen.
- **Template step**, **template safety item**, **template attachment** (`app.checklist_template_step`, `app.checklist_template_safety_item`, `app.checklist_template_attachment`): step definitions (check, number, text, photo, signature, pick list; number steps with unit, limits and out-of-range action), safety items, and where a template is offered or auto-attached.
- **Limit set** (`app.checklist_limit_set`): effective-dated limits per asset class or pack key, with a citation. Write-once; replaced by a new set.
- **Inspection instance** (`app.inspection_instance`): the tracker item: periodic or pre-use, state due, scheduled, performed, passed, failed or sealed.
- **Inspection record** and **inspection reading** (`app.inspection_record`, `app.inspection_reading`): one record per asset line and checklist run, with a snapshot reading per step (value as typed, unrounded number, unit, tolerance). Records are append-only except the supersede link; readings are insert-only.
- **Inspection addendum** (`app.inspection_addendum`): certificate attached, correction or note. Insert-only.
- **Pre-use check** (`app.inspection_preuse_check`): one submission per pre-use cycle and asset, with device time. Frozen.

**Rules that matter.**
- Work orders copy the step snapshot; editing a template never changes a running order.
- Out-of-range readings need a note and can create a work order (Run 13b).

**Physical:** (11 tables) `app.checklist_template`, `app.checklist_template_version`, `app.checklist_template_step`, `app.checklist_template_safety_item`, `app.checklist_template_attachment`, `app.checklist_limit_set`, `app.inspection_instance`, `app.inspection_record`, `app.inspection_reading`, `app.inspection_addendum`, `app.inspection_preuse_check`.

### 3.15 Calibration

**Purpose.** Calibration of instruments, as evidence for quality and food safety programs.

**Main entities.**
- **Calibration record** (`app.calibration_record`): one calibration of an instrument asset: when performed, by whom or by which provider, the reference standard and its certificate, procedure, occurred time and run, outcome. Sealed after approval; a correction is a superseding record and both stay visible (Run 15 PD26). Never purged.
- **Calibration point** (`app.calibration_point`): each test point with nominal value, unit, as-found and as-left values and tolerance; the in-tolerance flags are checked against the values by the database.

**Rules that matter.**
- Out of tolerance sets the instrument out of service (status event source calibration) and notifies the food safety role in the same transaction; return to service needs a passing calibration.
- The calibration schedule is a PM that completes from the signed calibration record (3.13).

**Physical:** (2 tables) `app.calibration_record`, `app.calibration_point`.

### 3.16 Inventory, costing, purchasing, vendor invoices

**Purpose.** Parts and stock in storerooms and bins, an append-only stock ledger with valuation, counting, transfers, reordering, requisitions, purchase orders, receipts, vendors and light vendor invoices.

**Main entities.**
- **Part** (`app.part`) with **alternate**, **attachment**, **class suitability**, **supplier number**, **unit conversion**, **vendor link**, **storeroom setting** (`app.part_alternate`, `app.part_attachment`, `app.part_class_suitability`, `app.part_supplier_number`, `app.part_uom_conversion`, `app.part_vendor`, `app.part_storeroom_setting`): the catalogue part and its facts. Key fields freeze after the first stock transaction. Safety data sheets are part attachments.
- **Unit of measure** (`app.unit_of_measure`): the organization's units.
- **Part flag check** and **part check warning** (`app.part_flag_check`, `app.part_check_warning`): pack rules that compare a part attribute (for example food grade) with an asset flag on issue or use, and the insert-only warnings they raised and their acknowledgment.
- **Part line review** (`app.part_line_review`): the insert-only review of a non-catalogue part line from a work order (linked, created or dismissed).
- **Stock location** (`app.stock_location`): a storeroom of a site or a bin of a storeroom of the same site.
- **Stock transaction** (`app.stock_transaction`): the ledger. Kinds receive, issue, return, scrap, adjust, transfer out, transfer in and opening; signed quantities in the base unit; unit cost and the costing method in force. Insert-only; a mistake is a compensating row.
- **Stock balance** (`app.stock_balance`): on hand per part and bin. A projection maintained only by a SECURITY DEFINER trigger on the ledger; the application role can only read it.
- **Stock reservation** (`app.stock_reservation`): quantities held for a work order or PM part line. Purge-supported, with a 400-day platform default after close.
- **Stock transfer** and **transfer line** (`app.stock_transfer`, `app.stock_transfer_line`): moves between storerooms with shipped and received quantities.
- **Count sheet** and **count line** (`app.count_sheet`, `app.count_line`): cycle counts by tier, blind snapshots, recounts.
- **Part cost**, **part price** (`app.part_cost`, `app.part_price`): the organization-wide average and last receipt cost per part (written with the ledger row), and an insert-only price history per vendor.
- **Costing cutover** (`app.costing_cutover`): one insert-only row each time the organization's costing method changes between average and FIFO, written when a second administrator approves the draft setting; `effective_at` is the database clock.
- **Part cost layer** and **layer consumption** (`app.part_cost_layer`, `app.part_cost_layer_consumption`): FIFO layers (quantity in at one unit cost, consumed oldest first) and the insert-only split of each consuming or restoring ledger row over the layers.
- **Reorder heartbeat** (`app.reorder_heartbeat`): the hourly reorder job's last run per organization.
- **Requisition**, **requisition line**, **requisition decision** (`app.requisition`, `app.requisition_line`, `app.requisition_decision`): requests to buy (standard, or direct for a work order; manual or reorder draft), lines, and insert-only approve, reject and change decisions.
- **Purchase order**, **line**, **revision**, **send record** (`app.purchase_order`, `app.purchase_order_line`, `app.purchase_order_revision`, `app.purchase_order_send_record`): orders from draft to closed or cancelled, lines traced to requisition lines, insert-only revisions with before and after, and insert-only records of sending (never an email address).
- **Receipt** and **receipt line** (`app.po_receipt`, `app.po_receipt_line`): insert-only receipt headers (standard or direct) and lines (receive or return; held, accepted or returned).
- **Vendor**, **vendor contact**, **insurance certificate** (`app.vendor`, `app.vendor_contact`, `app.vendor_insurance_certificate`): suppliers, their people, and certificate files with expiry.
- **Vendor invoice** and **invoice line** (`app.vendor_invoice`, `app.vendor_invoice_line`): an invoice recorded against a purchase order, for information only: no matching, no payment, no accounting entry, no change to stock or posted cost, USD only. Never edited; a correction voids and re-enters (Run 16).

**Rules that matter.**
- Every inventory table is registered (40 of 40).
- Valuation is derived, not stored: see section 6.2 (RS19-15).
- There is no general ledger posting and no depreciation.

**Physical:** (40 tables) `app.part`, `app.part_alternate`, `app.part_attachment`, `app.part_check_warning`, `app.part_class_suitability`, `app.part_cost`, `app.part_cost_layer`, `app.part_cost_layer_consumption`, `app.part_flag_check`, `app.part_line_review`, `app.part_price`, `app.part_storeroom_setting`, `app.part_supplier_number`, `app.part_uom_conversion`, `app.part_vendor`, `app.unit_of_measure`, `app.costing_cutover`, `app.count_sheet`, `app.count_line`, `app.stock_location`, `app.stock_balance`, `app.stock_reservation`, `app.stock_transaction`, `app.stock_transfer`, `app.stock_transfer_line`, `app.reorder_heartbeat`, `app.requisition`, `app.requisition_line`, `app.requisition_decision`, `app.purchase_order`, `app.purchase_order_line`, `app.purchase_order_revision`, `app.purchase_order_send_record`, `app.po_receipt`, `app.po_receipt_line`, `app.vendor`, `app.vendor_contact`, `app.vendor_insurance_certificate`, `app.vendor_invoice`, `app.vendor_invoice_line`.

### 3.17 Refrigerant

**Purpose.** The HVAC and refrigerant pack's own ledger: refrigerant added to, recovered from or disposed of per appliance circuit, cylinder tracking, leak-rate restatements and imported history. These are the only tables named for one pack.

**Main entities.**
- **Refrigerant transaction** (`app.refrigerant_transaction`): one charge, recovery or disposal on one appliance (an asset of the refrigerant appliance class), optionally from a cylinder and on a work order. Insert-only.
- **Refrigerant transaction addendum** (`app.refrigerant_transaction_addendum`): later documentation of a transaction (contractor papers and so on), so the transaction stays unchanged. Insert-only.
- **Refrigerant cylinder** (`app.refrigerant_cylinder`): one cylinder or lot of one refrigerant at its home site, with size, tare, status, condition and bin.
- **Cylinder event** (`app.refrigerant_cylinder_event`): receive, weigh out, weigh in, count, disposition or variance note. Each event stamps its own tare and net weight. Insert-only.
- **Refrigerant restatement** (`app.refrigerant_restatement`): one row per old run and new run pair when a leak-rate calculation is superseded, written by the restatement job. Insert-only.
- **Imported history row** (`app.imported_history_row`): staging of imported refrigerant history. Not a transaction: a committed import writes pending rows only; a person with the accept permission accepts or rejects each.

**Rules that matter.**
- Cylinder events are append-only; the cylinder master is editable: the application role may update size, tare, status, condition, bin, notes and the retire columns, and a trigger blocks changes only after retirement. Past results stand because each event stamps its own tare (RF19-5, RS19-4).
- Leak rates are calculation runs (3.6); a correction is a superseding run plus a restatement, never an edit.
- Exceedances are pack records raised with a write-once source reference.

**Physical:** (6 tables) `app.refrigerant_transaction`, `app.refrigerant_transaction_addendum`, `app.refrigerant_cylinder`, `app.refrigerant_cylinder_event`, `app.refrigerant_restatement`, `app.imported_history_row`.

### 3.18 Food

**Purpose.** The food pack supports food safety programs (equipment hygiene, food-contact parts, calibration, record review, corrective actions). It has no tables of its own: it is content over the shared tables.

**How it is carried.**
- Six pack record types on `app.pack_record` (corrective action, correction, record review, broken part, outside record, imported record); four of them are regulated.
- Food-contact status as three exclusive asset flags (`app.asset_pack_flag`); `food_grade` as a protected part attribute checked by part flag checks (3.16).
- Calibration records and calibration-kind PMs (3.15, 3.13).
- Review tasks that complete from a signed record review (3.6).
- The import kind `food_outside_records` (3.10): imported outside records are flagged imported and never become regulated types.
- The `food` permission area (create, reclassify, view) in `platform.permission`.

**Rules that matter.** Corrective action and correction are regulated record types; closed ones take addenda only; reclassification is a person's audited act and both versions stay (Run 15 PD28).

**Physical:** none (0 tables). This domain has no tables of its own; its records are in the pack record table (3.6) and the other shared tables named above.

### 3.19 Healthcare

**Purpose.** The healthcare facilities pack supports life-safety programs (impairments, fire watch, agency inspections, plans, emergency supplies, doors). It has no tables of its own.

**How it is carried.**
- Ten `hcf_*` pack record types on `app.pack_record`; eight of them are regulated. An impairment is a regulated pack record on a location with a life-safety system asset reference, start and end instants and a late flag.
- The 10-hour limit lives only in the hour clock template, with a strict "more than" breach flag (3.12).
- Fire watch uses timed entries (3.6).
- Restoration sign-off uses a signature slot with a "performed the repair" separation set (3.7).
- Life-safety request category (3.11), door asset class flags, controlled documents for fire control plans (3.9).
- External auditors use `external_read` accounts, view only (3.2).

**Rules that matter.** The pack stores no patient information and ships no standards text or intervals (Run 13b HR1, HR29).

**Physical:** none (0 tables). This domain has no tables of its own; its records are in the pack record table (3.6) and the other shared tables named above.

### 3.20 Reporting and KPIs

**Purpose.** Versioned KPI definitions with stored snapshots, alerts, saved reports, dashboards, schedules and exports, plus BI access and data-quality signals.

**Main entities.**
- **KPI definition** and **KPI definition version** (`app.kpi_definition`, `app.kpi_definition_version`): a KPI per organization (family work, PM, reliability, cost, inventory, purchasing, data quality, compliance), and versions with status draft, approved or superseded, parameters and formula text. A version is approved by someone other than its author.
- **KPI snapshot** (`app.kpi_snapshot`): one computed value of a KPI version for a scope and a closed period (day, week, month): numerator, denominator, value, exclusions, computed time. Insert-only; a recomputation is a new snapshot that supersedes the old one.
- **KPI target** (`app.kpi_target`): a target per site or organization-wide.
- **KPI alert rule**, **alert recipient**, **alert firing** (`app.kpi_alert_rule`, `app.kpi_alert_recipient`, `app.kpi_alert_firing`): threshold alerts, their users (no addresses stored), and insert-only firings.
- **Saved report**, **report share** (`app.saved_report`, `app.report_share`): builder definitions (never data) and their audience by role, narrowed by site.
- **Report schedule**, **schedule recipient**, **schedule run**, **report delivery** (`app.report_schedule`, `app.report_schedule_recipient`, `app.report_schedule_run`, `app.report_delivery`): scheduled deliveries of a saved report or dashboard, their users, the claim row per period, and the insert-only outcome per recipient.
- **Report export request** (`app.report_export_request`): a queued export of a report.
- **Report budget** (`app.report_budget`): a site's monthly budget per category for budget-versus-actual reports.
- **Dashboard** and **dashboard tile** (`app.dashboard`, `app.dashboard_tile`): role default, operations, custom and personal dashboards and their tiles.
- **Downtime cost rate** (`app.downtime_cost_rate`): the organization's own downtime cost per hour, effective-dated.
- **Data quality item** (`app.data_quality_item`): a recorded data-quality signal. Warnings never block a technician.
- **BI login** (`reporting.bi_login`): the installation registry of per-organization BI login roles. Owner only. BI logins hold SELECT on the 5 `bi_*` views; the views (security_invoker) read 10 app tables under the `ww_bi_read` policy, organization-wide, without site scope (RS19-12).

**Rules that matter.**
- A KPI is computed by the definition version in force and shows it; stored snapshots are "as of" their computation (section 6.2).
- Report deliveries, exports and schedules store users, never email addresses.

**Physical:** (20 tables) `app.kpi_definition`, `app.kpi_definition_version`, `app.kpi_snapshot`, `app.kpi_target`, `app.kpi_alert_rule`, `app.kpi_alert_recipient`, `app.kpi_alert_firing`, `app.saved_report`, `app.report_share`, `app.report_schedule`, `app.report_schedule_recipient`, `app.report_schedule_run`, `app.report_delivery`, `app.report_export_request`, `app.report_budget`, `app.dashboard`, `app.dashboard_tile`, `app.data_quality_item`, `app.downtime_cost_rate`, `reporting.bi_login`.

### 3.21 Automation and webhooks

**Purpose.** Organization-defined rules that react to audit events with a small set of safe actions, and signed, pull-only webhooks for outside systems.

**Main entities.**
- **Automation rule** and **rule version** (`app.automation_rule`, `app.automation_rule_version`): a rule with code, priority and state, and insert-only versions holding its condition and up to three actions.
- **Automation run** and **run action** (`app.automation_run`, `app.automation_run_action`): one row per match (pending, executed, skipped, throttled, loop blocked, failed, dry run) and one per action, keyed so a restart never repeats a done action. Purge-supported, 400-day platform default.
- **Automation cursor** and **engine state** (`app.automation_cursor`, `app.automation_engine_state`): the audit-event read position and the organization kill switch.
- **Webhook subscription** and **webhook cursor** (`app.webhook_subscription`, `app.webhook_cursor`): a service account's subscription to event types (optionally narrowed by site), with a protected secret; and its sequence positions.
- **Webhook event** and **webhook delivery log** (`app.webhook_event`, `app.webhook_delivery_log`): the insert-only signed outbox of thin events (90-day platform default) and the insert-only log of pulls, acknowledgements and per-event outcomes (400-day platform default).

**Rules that matter.**
- Rule actions are limited to notify, assign, set a field and create a work order. Rules cannot sign, close, change clocks, delay safety escalations or create regulated records.
- Webhooks are pull only; there is no outbound push in this release. The webhook feed has no sandbox check (mail and push are suppressed for sandboxes; webhooks are not).

**Physical:** (10 tables) `app.automation_rule`, `app.automation_rule_version`, `app.automation_run`, `app.automation_run_action`, `app.automation_cursor`, `app.automation_engine_state`, `app.webhook_subscription`, `app.webhook_cursor`, `app.webhook_event`, `app.webhook_delivery_log`.

### 3.22 Notifications and outboxes

**Purpose.** In-app, email and push notices to users, with templates, preferences, escalation and a delivery log, all sent through an outbox by the worker.

**Main entities.**
- **Notification type** (`platform.notification_type`): the installation's catalog of notice kinds.
- **Notification** (`app.notification`): a notice to a user (in-app inbox), optionally addressed by role audience.
- **Notification template** (`app.notification_template`): dual-scope templates (platform default rows and organization overrides), English only.
- **Notification preference** (`app.notification_preference`): a person's channel choices and quiet hours.
- **Escalation rule** (`app.escalation_rule`): what happens when a notice is not acknowledged.
- **Outbox message** (`app.outbox_message`): one message per channel (in-app, email, push), status pending, sending, sent, retrying, dead or suppressed. A working table.
- **Delivery log entry** (`app.delivery_log_entry`): the insert-only outcome of each delivery attempt. Purge-supported.
- **Contact mail outbox** (`app.contact_mail_outbox`): emails to a request's anonymous contact. No address or text is stored; the address is read at send time. Purge-supported.

**Rules that matter.**
- Email goes only to the licensee's own mail server when configured (Run 17). No real push sender ships in this release; only the fake provider sends (RF19-15, RS19-8).
- Sandbox outboxes are suppressed.

**Physical:** (8 tables) `platform.notification_type`, `app.notification`, `app.notification_preference`, `app.notification_template`, `app.escalation_rule`, `app.outbox_message`, `app.delivery_log_entry`, `app.contact_mail_outbox`.

### 3.23 Mobile and sync

**Purpose.** The native technician app: registered devices, rotating device-bound tokens, offline sync with conflicts and quarantine, push registration and documents marked for offline use.

**Main entities.**
- **Mobile device** (`app.mobile_device`): one row per app install, status active, revoked, wipe requested, wipe acknowledged or wiped. Revoked, never deleted. Holds a device secret hash used by the quarantine intake (left out of the export).
- **Mobile refresh token** (`app.mobile_refresh_token`): rotating, device-bound refresh tokens (hash only) with a short-lived encrypted grace answer that is cleared once read (RS19-18). Leaves only through a definer purge function.
- **Mobile sync run** and **sync state** (`app.mobile_sync_run`, `app.mobile_sync_state`): insert-only counts per finished sync, and the download cursor per device and collection. Both purged by definer functions after their windows.
- **Sync conflict** (`app.sync_conflict`): device value versus server value, resolved by a planner. Never deleted.
- **Sync quarantine item** and **quarantine rate** (`app.sync_quarantine_item`, `app.sync_quarantine_rate`): the held envelope of an operation from a deactivated user, revoked device or lost authority (quarantine, never discard), and a per-device per-minute counter for the intake limit.
- **Push provider setting** and **push registration** (`app.push_provider_setting`, `app.push_registration`): the provider configuration (versioned, approved, credential encrypted) and one encrypted device push token per device and provider.
- **Offline document mark** (`app.offline_document_mark`): marks an asset document or a part safety data sheet for offline download. Retired, not deleted.

**Rules that matter.**
- Replays are accepted only as the original user's operations with idempotency keys; regulated records refuse a `sync` source and keep the late flag.
- The ageing notice for held quarantine items (Run 8 OS4/DS6) is not built (RF19-17, RS19-21).

**Physical:** (10 tables) `app.mobile_device`, `app.mobile_refresh_token`, `app.mobile_sync_run`, `app.mobile_sync_state`, `app.sync_conflict`, `app.sync_quarantine_item`, `app.sync_quarantine_rate`, `app.push_provider_setting`, `app.push_registration`, `app.offline_document_mark`.

### 3.24 Collaboration

**Purpose.** Working together on records: comments with mentions, projects that group work, and custody of portable assets.

**Main entities.**
- **Comment** (`app.comment`): a comment on a request or a work order, internal or visible to the requester, of kind comment, information request and others. [OR].
- **Comment revision**, **mention**, **attachment** (`app.comment_revision`, `app.comment_mention`, `app.comment_attachment`): the insert-only text before each edit, the people a comment notified (a role mention resolves to a snapshot of members), and files.
- **Project** (`app.project`): a group of work with an owner, state draft, active, on hold, closed or cancelled.
- **Custody record** (`app.custody_record`): check-out and check-in of a portable asset to a person, with due-back time, condition out and in, and overdue escalation. Frozen once returned. [OR].

**Rules that matter.**
- Comment families are purge-supported with the request family.
- An asset cannot be retired or transferred while checked out.

**Physical:** (6 tables) `app.comment`, `app.comment_revision`, `app.comment_mention`, `app.comment_attachment`, `app.project`, `app.custody_record`.

---

## 4. Retention-governed register

### 4.1 Counts
| Fact | Count |
|---|---:|
| Record types in `rules.record_type` | 286 |
| Distinct tables they name | 215 |
| Retention-governed | 286 (all) |
| Regulated | 85 |
| Purge supported | 21 |
| Owned by a pack (`pack_code` set) | 68, from 12 packs |
| Core (no pack) | 218 |

Pack-owned record types by pack: hvac_refrigerant 15 (14 regulated); test_pack 12 (2 regulated); healthcare 10 (8 regulated); fleet 8 (7 regulated); food 6 (4 regulated); safety_energy_control 6 (5 regulated); safety_permits 4 (4 regulated); safety_equipment 2 (1 regulated); safety_ppe 2 (2 regulated); regulated_records 1 (1 regulated); safety 1 (1 regulated); safety_incidents 1 (1 regulated).

The rule is simple: a record type is registered if and only if it has a row in `rules.record_type`, and every registered record type is retention-governed. A table can carry several record types (for example `app.pack_record` carries 65 and `app.work_order_permit` 6). The data dictionary shows "Retention-governed: no" for many registered tables; that line is wrong (RF19-20).

Query: `SELECT count(*), count(DISTINCT table_name), count(*) FILTER (WHERE retention_governed), count(*) FILTER (WHERE purge_supported), count(*) FILTER (WHERE regulated), count(*) FILTER (WHERE pack_code IS NOT NULL) FROM rules.record_type;`

### 4.2 By owning module
| Owning module | Record types | Regulated | Purge supported |
|---|---:|---:|---:|
| records | 74 | 50 | 0 |
| work | 37 | 17 | 0 |
| inventory | 26 | 2 | 1 |
| assets | 22 | 0 | 0 |
| scheduling | 18 | 5 | 0 |
| purchasing | 16 | 0 | 0 |
| identity | 13 | 5 | 0 |
| reporting | 13 | 0 | 0 |
| mobile | 9 | 0 | 4 |
| platform | 7 | 0 | 0 |
| access | 6 | 0 | 0 |
| refrigerant | 6 | 4 | 0 |
| requests | 5 | 0 | 5 |
| retention | 5 | 0 | 0 |
| audit | 4 | 0 | 1 |
| automation | 4 | 0 | 2 |
| comments | 4 | 0 | 4 |
| calculations | 3 | 2 | 0 |
| config | 3 | 0 | 0 |
| clocks | 2 | 0 | 0 |
| imports | 2 | 0 | 2 |
| tenancy | 2 | 0 | 0 |
| exports | 1 | 0 | 0 |
| files | 1 | 0 | 0 |
| labels | 1 | 0 | 1 |
| locations | 1 | 0 | 0 |
| notifications | 1 | 0 | 1 |
| **Total** | **286** | **85** | **21** |

### 4.3 Purge paths
- **Under the guard.** The application role deletes rows of purge-supported types on tables carrying `rules.tg_guard_retention_delete`; the trigger refuses a delete inside the retention period or under a legal hold, and the purge is recorded in `rules.purge_record`.
- **Through definer functions.** The anonymous request family is purged by `rules.purge_request_family`; mobile refresh tokens, sync runs, sync state and push registrations by `app.purge_mobile_refresh_tokens`, `app.purge_mobile_sync_runs`, `app.purge_mobile_sync_state` and `app.purge_push_registrations`. These run as the owner through narrow owner policies.
- The 21 purge-supported record types: `automation_run`, `automation_run_action`, `comment`, `comment_attachment`, `comment_mention`, `comment_revision`, `contact_mail_outbox`, `delivery_log`, `export_manifest`, `import_batch`, `import_row_result`, `label_print`, `mobile_refresh_token`, `mobile_sync_run`, `mobile_sync_state`, `push_registration`, `request_attachment`, `request_contact`, `request_status_history`, `stock_reservation`, `work_request`.

Query: `SELECT owning_module, count(*), count(*) FILTER (WHERE regulated), count(*) FILTER (WHERE purge_supported) FROM rules.record_type GROUP BY 1 ORDER BY 2 DESC;`

---

## 5. Default retention policies

The Run 19 database holds 61 retention policies, and all 61 have no organization (`org_id` NULL): they are defaults, not any organization's choice. They are of two kinds: 53 `pack_default` and 8 `platform_default`. Pack defaults come from 6 loaded pack content versions; platform defaults come from the system seed. An organization may set its own policy per record type; a period shorter than a source floor needs a recorded acknowledgment (3.4). Earlier documents (v2 section 14.10, the Run 1 as-built list S13) say no defaults are seeded; that is no longer true, and whether the seeded defaults are wanted is asked in RS19-13.

**By scope, basis and unit:**

| Scope | Basis | Unit | Policies | Shortest | Longest |
|---|---|---|---:|---:|---:|
| pack_default | company_policy | day | 2 | 1 | 1 |
| pack_default | company_policy | month | 2 | 12 | 12 |
| pack_default | regulation | month | 37 | 3 | 36 |
| pack_default | regulation | year | 12 | 1 | 3 |
| platform_default | company_policy | day | 8 | 30 | 400 |

**The 8 platform defaults** (all company policy, none a legal period): `automation_run` 400 days from created; `record_packet` 30 days from created; `report_delivery` 400 days from created; `report_export` 30 days from created; `stock_reservation` 400 days from closed; `webhook_delivery_log` 400 days from created; `webhook_event` 90 days from created; `work_request` 30 days from spam marked.

**Pack defaults by pack of the record type:** (core record types) 17; hvac_refrigerant 17; fleet 7; food 4; test_pack 4; safety_permits 3; safety 1. The 17 pack defaults on record types without a pack code come from the fleet (6), HVAC and refrigerant (7) and food (4) content versions; they cover shared records such as work orders, assets, inspections, calibration records, qualification status history and the refrigerant ledger tables (whose record types carry no pack code).

**Clock anchors over all 61:** own event 50; linked record event 10; later of 1.

Query (list all defaults):

```sql
SELECT p.scope, coalesce(rt.pack_code, '(core)') AS pack, rt.code, p.period_value, p.period_unit, p.basis,
       p.trigger_event, p.anchor_kind, p.effective_from, p.effective_to
FROM rules.retention_policy p JOIN rules.record_type rt ON rt.id = p.record_type_id
WHERE p.org_id IS NULL
ORDER BY p.scope, pack, rt.code;
```

---

## 6. Signatures and derived values

### 6.1 Signatures: two carriers, one set of rules
One logical Signature is stored in two tables (RS19-17):

| | `app.signature` | `app.record_signature` |
|---|---|---|
| Subjects | work_order, work_order_step, inspection_record, work_order_closeout, work_order_approval, work_order_addendum (six) | pack_record, certification, work_order_permit, document_revision, pack_record_addendum (five) |
| Signed content | in `app.signature_content` (versioned) | in the row (`signed_content`) |
| Person only | `signer_actor_kind = 'person'` | `actor_kind = 'human'` (RF19-18) |
| Methods | session, credential, PIN, credential and second factor, device PIN offline | session, credential, PIN, credential and second factor, credential in session |
| Change | only the supersede columns, and not once the order is closed | none: insert-only |

**Shared rules.**
- Each signature names the signer, the meaning (and a meaning label), the level (simple or Part 11), the method, the record version and a hash of the record with its algorithm.
- `signed_at` must be within 120 seconds of the database clock (trigger on both tables).
- Part 11 level requires the stronger methods named above; a device PIN signature made offline is simple level only.
- Required signers, separation of duties and identity attestation come from signature slot rules (3.7); per-type level and step-up from the organization's settings.
- A nightly verification run checks both stores and records the result (`app.signature_verification_run`).
- The audit event echoes each signature (3.3), but the signature tables are the record.

### 6.2 Derived, not stored
- **KPIs.** A KPI shown live is computed at read time by the approved definition version. A stored KPI is a **snapshot**: an insert-only row with numerator, denominator, value, period, the definition version used and the computed time, superseded (never updated) when recomputed. Reports and dashboards say which they show. Displayed figures must match the definition displayed with them.
- **Downtime** is derived from asset status events; it is not stored as a separate fact.
- **Stock on hand** is the ledger; `app.stock_balance` is a trigger-maintained projection of it, not an independent figure.
- **Costing.** The method in force is the latest `app.costing_cutover` row (average or FIFO). `app.part_cost` holds the running average and last receipt cost and, under FIFO, the next layer sequence and the uncovered quantity. FIFO layers and their consumption are stored as insert-only facts. Stock value is not stored: it is read from the view `app.part_valuation` (method, average cost, open quantity, open value, next issue cost, valuation unit cost), which reporting uses. The older rule "stock value = on hand x average" no longer describes the product (RS19-15).
- **Calculations** (leak rates, elapsed times, tolerance comparisons) are stored as runs with input and result hashes; a correction is a new run that supersedes the old one, and dependent restatements are recorded (3.6, 3.17).
- **Warranty status** and **qualification status** "expiring" are derived from dates at read time.

---

## 7. Sensitive attributes

The columns below match the query `attname ~ '(_enc|verifier|secret|token_hash|key_hash|_hash_key)$' OR attname LIKE '%secret%'` over the product schemas (32 columns):

- `app.api_key.key_hash`
- `app.badge_token.pin_verifier`
- `app.badge_token.token_hash`
- `app.credential.password_verifier`
- `app.identity_provider.client_secret_enc`
- `app.intake_link.token_hash`
- `app.invitation.token_hash`
- `app.mfa_factor.secret_enc`
- `app.mobile_device.secret_hash`
- `app.mobile_device.secret_issued_at`
- `app.mobile_refresh_token.grace_response_enc`
- `app.mobile_refresh_token.token_hash`
- `app.password_reset_request.token_hash`
- `app.push_provider_setting.credential_enc`
- `app.push_registration.token_enc`
- `app.recovery_code.code_verifier`
- `app.request_contact.confirm_token_hash`
- `app.request_contact.status_token_hash`
- `app.session.access_token_hash`
- `app.session.token_hash`
- `app.tenant_configuration.mail_secret_enc`
- `app.webhook_event.secret_version`
- `app.webhook_subscription.secret_last4`
- `app.webhook_subscription.secret_protected`
- `app.webhook_subscription.secret_version`
- `app.work_request.submission_token_hash`
- `platform.operator_credential.password_verifier`
- `platform.operator_mfa_factor.secret_enc`
- `platform.operator_password_reset_request.token_hash`
- `platform.operator_recovery_code.code_verifier`
- `platform.operator_session.token_hash`
- `platform.organization.identifier_hash_key`

**How they are protected.**
- Plain secrets are never stored: passwords and PINs as verifiers, tokens as SHA-256 hashes, provider credentials and TOTP secrets as Data Protection ciphertext (`*_enc`), the webhook secret as protected ciphertext with only its last four characters in clear. `webhook_event.secret_version`, `webhook_subscription.secret_version`, `webhook_subscription.secret_last4` and `mobile_device.secret_issued_at` match the query but hold no secret material.
- **Export.** The complete tenant export covers every table with `org_id` in the platform, app, audit and rules schemas (`ExportService.cs:858`; `reporting.bi_login` is not exported) and redacts secret columns by rule (`ExportService.IsSecretColumn`: a fixed list plus any `*_token_hash`, `*_protected`, `*_enc`, `*_verifier` and `*_verifiers` column). `ExportExclusions.cs` (backend/src/Wrenchwell.Modules.Exports) leaves out whole tables that are credentials or personal settings: `app.mobile_refresh_token`, `app.push_registration`, `app.push_provider_setting`, `app.intake_link_qr_once` and `app.person_preference`; and the columns `app.mobile_device.secret_hash` and `app.session.access_token_hash`, which do not leave even redacted.
- The operator realm and `platform.organization` carry no `org_id` and so are outside the tenant export. `platform.organization.identifier_hash_key` (the key used to hash identifiers such as request source addresses) is not readable by the application or operator roles and is read only through `platform.org_identifier_hash_key()`.
- Also sensitive, not matched by the query above: `app.credential.previous_verifiers` and `platform.operator_credential.previous_verifiers` (redacted by the export's fixed list), `app.intake_link_qr_once.qr_token_sealed` (the sealed live QR token; the table is excluded from export) and `app.idempotency_key.response_body` (redacted; it can hold a value shown once).
- Integrity hashes (file hash, audit chain hashes, record hashes on signatures, calculation hashes) are not secrets and are exported.
- Personal data in ordinary columns (names, emails, phone numbers of users, vendor contacts and anonymous requesters) is tenant data and is exported. Erasure of personal data inside retention periods is still an open legal question (section 8).

---

## 8. Open items

Findings that touch the data model, by id only; details are in [run19-drift-record.md](run19-drift-record.md):

- **RF19-3** (RS19-2): audit chain head advanced by the application role without a monotonic guard.
- **RF19-4** (RS19-3): export manifest not frozen after completion.
- **RF19-5** (RS19-4): refrigerant cylinder master editable.
- **RF19-18**: two words ("person", "human") for the person-only signature rule.
- **RF19-24**: no same-organization check between a retention stamp or acknowledgment and its policy.
- **RF19-25**: tables updatable by the application role without `tg_immutable_keys`.

Also carried, not decided here: erasure of personal data inside retention periods (counsel); the pack/FIFO scope ruling; whether the seeded default policies are wanted (RS19-13). Real exclusions of the product remain: no depreciation or general ledger, no licence enforcement, no telemetry ingestion, no patient data.

*Wrenchwell Logical Data Model v3 - Run 19, 2026-12-10. Written from main 6507b61f and the live Run 19 schema.*
