# Wrenchwell - Logical Data Model v1

> **Run 19 pointer (2026-12-10):** kept as history and not updated. The current description is [Wrenchwell_Logical_Data_Model_v3.md](Wrenchwell_Logical_Data_Model_v3.md) and [Wrenchwell_PDM_v3.html](Wrenchwell_PDM_v3.html). Differences found against the code are in [run19-drift-record.md](run19-drift-record.md).

**Artifact 3 of 6 (Architecture Standard section 5).** Run 1, slice S1 Foundation (68 items). Date 2026-10-30. Business language only: no physical types, no index strategy, no table names. The Physical Data Model (artifact 4) expresses these entities in PostgreSQL 18.
**Governing inputs:** Podium2_Architecture_Standard section 5; Podium2_Standards_Guide (C5 entity-local time, C7 configurable timeout, C1 preferences stored on the server); Runs\Run1\scope.md; Runs\Run1\work\arch_decisions_brief.md (decisions A1 to A27 and the AMENDMENTS, which win on conflict); the four persona consults (Anil Raman, Walter Fontaine, Priya Nair, Rosalie Thibodeaux; AI lenses, not credentialed reviewers); Business_Requirements modules C and H, the decision register and the overlap owner table of panel review 01 section 3; Products\Wrenchwell.json.

---

## 0. How to read this model

### 0.1 Notation
- **(R)** required, **(O)** optional. "Unique within Organization" means unique among the organization's records of that entity, never across organizations.
- **Tenant-owned: Yes** means the entity belongs to exactly one Organization and carries it as a mandatory attribute. **No** means platform-level (operator or system-defined) data with no Organization owner, or an entity whose Organization link is optional and stated.
- **Retention-governed: Yes** means the entity is a registered Record Type in the retention engine (PLT-23, WOM-49): it may not be deleted by a user inside its retention period, it receives a Retention Stamp, and legal holds can reach it. The S1 list is the one ruled in amendment A8 (audit rows, users and roles, qualifications, assets and status history, locations, asset documents, meters and readings, import batches, API key events, holds, purge records, export manifests), plus two additions recommended by Walter Fontaine section 2 (label issuance, notification delivery log) that the Orchestrator session may strike. **No** means the entity is kept by default (D10a) and is archived or made inactive rather than deleted, but is not a registered Record Type in S1.
- **Offline-ready [OR]** marks entities that additionally carry the offline-ready stamps of 0.3.
- **Trace** names the S1 business requirement IDs the entity serves, then decision IDs. An entity marked **Infrastructure** is justified by a PLT item that needs stored state rather than by an asset-domain requirement.

### 0.2 Tenancy language (resolves the Priya Nair naming question; amendment A2/A3)
**Organization is the tenant.** The customer organization that holds the licence is an Organization; a PLT-09 "tenant" and an Organization are the same thing. There is no second tenant concept and no "organizations within a tenant". Business units, plants and branches are Sites of one Organization. A site or location is never called an org. Every tenant-owned entity carries its Organization; cross-organization access is "not found" by construction (PLT-09, PLT-10, DH2).

### 0.3 Attributes common to every entity (stated once, not repeated below)
- **Permanent identifier**: application-assigned, never editable, never reused. For [OR] entities the client may supply it so that a record created without a connection keeps the same identity once sent; a second, different payload for the same identifier is refused (A4, A12).
- **Organization** (R) on every tenant-owned entity.
- **Created at / Created by** and **Last changed at / Last changed by** (A6).
- **Version number**: increments on every change; used to detect two people editing at once (A6).
- **Lifecycle, not deletion** (A5): there is no generic "deleted" marker. A User is deactivated; an Asset is retired or disposed; other entities move to an inactive, archived, superseded or released state where the business needs it. Retention-governed entities cannot be removed by any user action. Where an [OR] entity can ever be removed, the removal is recorded as a tombstone so a device learns of it.
- **[OR] stamps**: Device identifier (O), Device time (O, as claimed by the device), Received time (R, server clock, of record - DE4, Walter section 6). The server time is the record; device time is evidence and is flagged when it differs by more than a tolerance.
- **Time**: instants are stored once in universal time and shown in the owning Site's own time zone, always labelled (Standards Guide C5, A22).

### 0.4 Domains and entity count
| Domain | Entities |
|---|---|
| 1 Platform and Tenancy | 13 |
| 2 Identity and Access | 22 |
| 3 Audit and Records | 9 |
| 4 Configuration and Rules | 18 |
| 5 Locations and Assets | 25 |
| 6 Import and Files | 4 |
| **Total** | **91** |

---

## 1. Platform and Tenancy

### P1 Organization
- **Purpose:** the customer organization that holds the licence; the unit of isolation, configuration, backup and export (PLT-09).
- **Attributes:** Name (R, unique across the installation); Short code (R, unique); Status (R: provisioning, active, suspended, offboarding, offboarded); Created from template (O); Deployment mode flag - installed or hosted (R); Default time zone (R); Default language and currency (fixed English/USD by P3, shown for completeness).
- **Relationships:** owns every tenant-owned entity (1 to many); has many Sites (1 to many); has exactly one Tenant Configuration (1 to 1); has many Pack Switches, Tenant Limits, Users, Roles; is the subject of Tenant Lifecycle Events and Support Grants.
- **Rules:** suspended means no sign-in and background work paused, data intact (PLT-43, Priya GWT PLT-09); not deletable - offboarding leads to export then keep-or-purge by contract and retention (PLT-47, D10); a request with no resolvable Organization is rejected, never defaulted (domain ruling, A3); an installation always has at least one Organization, and a licensee-operated install normally has one.
- **Tenant-owned:** No (it is the owner). **Retention-governed:** No (platform registry; never deleted; its lifecycle is recorded in P6).
- **Trace:** PLT-09, PLT-10, PLT-11, PLT-43, PLT-45; A2, A3, A19, DH2.

### P2 Site
- **Purpose:** a physical place the Organization maintains; the first level of the location tree and the unit for permissions, settings, calendars and time zones (PLT-11, AST-01).
- **Attributes:** Name (R, unique within Organization); Address (R); Coordinates - latitude and longitude (O now, stored from day one for the later map, DC6, AST-27); Time zone (R); Contact name and contact details (O); Business calendar (O, see P3); Active status (R: active, closed).
- **Relationships:** is the root Location Node of its tree (1 to 1 with a root-type Location Node L2); belongs to one Organization; scoped by Site Scope entries (I12); may be targeted by Pack Switches; has one Business Calendar.
- **Rules:** a site without a time zone is refused (Anil GWT AST-01); a Site is a root Location Node and is never a child; closing a Site does not delete its locations or assets; sites are not deletable.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (as part of locations).
- **Trace:** AST-01, PLT-11, PLT-39; A23, DC1, DC6.

### P3 Business Calendar
- **Purpose:** working days, working hours and non-working days for a Site, used for due-date and escalation arithmetic by later slices (PLT-39).
- **Attributes:** Site (R, one calendar per site); Working pattern - per weekday start and end (R); Dated exceptions (O, repeating): date, kind (closed or extra working day), note; Effective from (R).
- **Relationships:** belongs to one Site; a default calendar may be set on the Organization's configuration for sites without one.
- **Rules:** times are interpreted in the Site's time zone (C5); exceptions are added, never overwritten, once used by a computed date (history kept as superseding entries).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-39, PLT-11.

### P4 Operator
- **Purpose:** a CascadingWave platform staff account that uses the operator console, separate from tenant administrators (PLT-43).
- **Attributes:** Name (R); Email (R, unique across the installation); Status (R: active, deactivated); Operator role (R: console administrator, support).
- **Relationships:** has Credential and MFA Factors (a Credential belongs to a User or an Operator, never both); creates Tenant Lifecycle Events; receives Support Grants.
- **Rules:** operators have no access to tenant data by default (PLT-43); an operator with MFA off cannot sign in (Priya GWT PLT-43); operators are deactivated, never deleted; operator sign-in is a separate sign-in realm from tenant users.
- **Tenant-owned:** No. **Retention-governed:** Yes (operator actions are platform-ledger records; Walter section 1).
- **Trace:** PLT-43, PLT-13; A3, A19. **Infrastructure** (hosted mode; designed in per DH10).

### P5 Tenant Provisioning Template
- **Purpose:** a reusable starting configuration used to create an Organization quickly and repeatably (PLT-44).
- **Attributes:** Name (R, unique); Default configuration values (R); Default Pack Switches (O); Default Roles to seed (R); First administrator invitation details (O); Version (R); Active (R).
- **Relationships:** is applied to zero or many Organizations (an Organization records the template and version it came from); applied by an Operator.
- **Rules:** provisioning is scripted and logged (PLT-44); the template never copies data from another Organization (Priya GWT PLT-43).
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-44; A19.

### P6 Tenant Lifecycle Event
- **Purpose:** the dated record of create, suspend, reactivate, offboard-start, export-delivered, purged for an Organization, kept in the platform ledger that survives the tenant (PLT-43, PLT-47; Walter section 1).
- **Attributes:** Organization (R); Event kind (R); Occurred at (R); Operator (R); Reason (R for suspend, offboard, purge); Related Export Manifest or Purge Record (O).
- **Relationships:** belongs to one Organization; raised by one Operator; may reference A8 and A9.
- **Rules:** append-only; contains no tenant content, only identifiers and counts; survives the tenant's offboarding; nothing is purged inside a retention period or hold (PLT-47).
- **Tenant-owned:** No (platform ledger, but references an Organization). **Retention-governed:** Yes.
- **Trace:** PLT-43, PLT-47; A19, D10.

### P7 Support Grant
- **Purpose:** a time-limited permission from the tenant allowing named operator staff to see tenant data, fully logged and visible to the tenant (PLT-48 hook behind PLT-43's "no access by default").
- **Attributes:** Organization (R); Operator (R); Granted by (R, tenant administrator); Scope (R: which areas); Starts at and Expires at (R); Reason (R); Revoked at (O).
- **Relationships:** belongs to one Organization and one Operator; every use is an Audit Event (A1).
- **Rules:** no grant means no operator access to tenant data; a grant expires on its own and cannot be extended by the operator; the tenant can see all grants and their use. PLT-48 itself is not an S1 item (hosted); the entity is kept in the model because PLT-43's default-deny needs a defined exception path, and recorded as an open note in section 9.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (access record).
- **Trace:** PLT-43 (design); PLT-48 (not in S1, hosted); A3, A19. **Infrastructure.**

### P8 Tenant Limit
- **Purpose:** per-Organization rate, storage and job-queue limits so one tenant cannot degrade others (PLT-49).
- **Attributes:** Organization (R); Limit kind (R: requests per period, file storage, concurrent jobs, import size); Limit value and unit (R); Warning threshold (O); Effective from (R).
- **Relationships:** belongs to one Organization; consumption is derived (D8) and warnings raise Notifications.
- **Rules:** limits are set by an Operator (or the licence default); there are no per-seat limits (P2); a breach produces a specific refusal, never silent loss.
- **Tenant-owned:** Yes (operator-managed). **Retention-governed:** No.
- **Trace:** PLT-49; A3.

### P9 Tenant Configuration
- **Purpose:** the per-Organization settings: branding, mail settings, identity and session policy, notification defaults and retention defaults (PLT-45, PLT-38, PLT-19, PLT-28).
- **Attributes:** Organization (R, one per Organization); Branding - licensee display name (R), logo file (O), colours within the UI standard (O); Mail settings - server address, port, security mode, sender name and address, account name (O), account secret (O, secret); Password policy - minimum length, uniqueness depth, aging days (aging off by default unless the Regulated records pack is on, D12), lockout thresholds (R with defaults); Session policy - idle timeout, absolute timeout (R, configurable, C7); Single sign-on enabled (R); Default retention policy overrides (O); Default Business Calendar (O); Custom domain (O, later, PLT-45 Could); Product-diagnostics opt-in (R, default off, DH8).
- **Relationships:** belongs to one Organization; references a logo File Object (F4); defines the mail identity used by the Outbox (C17); single sign-on providers are I21.
- **Rules:** secrets are never shown after entry and never appear in logs or exports (PLT-21); a mail "test send" outcome is recorded as a Delivery Log Entry; every change is a Configuration Change (C6) and an Audit Event; no setting may cause a call to CascadingWave or to an unconfigured third party in installed mode (PLT-04, DH8); session timeout may be overridden per Role (I9).
- **Tenant-owned:** Yes. **Retention-governed:** No (changes are retained through audit).
- **Trace:** PLT-45, PLT-38, PLT-19, PLT-28, PLT-13, PLT-04, PLT-21; A14, A10, DH8, DH9.

### P10 Pack Switch
- **Purpose:** turns an industry pack on or off for an Organization or a single Site (Safety, Food, Regulated records, Fleet, HVAC and refrigerant, Healthcare) (PLT-12; D9, WOM-52).
- **Attributes:** Pack (R); Applies to (R: whole Organization, or one Site); Site (O); State (R: on, off); Changed by and reason (R on change); Effective from (R).
- **Relationships:** belongs to one Organization and one Pack (C9); optionally one Site.
- **Rules:** at most one effective switch per Pack and scope at a time; a site-level switch overrides the organization-level one; switching a pack off hides its content but never deletes records created under it (retention still applies); a Regulated records switch enables aging and re-authentication behaviours (D12, Priya).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-12, PLT-45; D9, A9.

### P11 Installation Profile
- **Purpose:** facts about this installation: product version, build, licensee name, deployment mode, installation identifier (PLT-05, PLT-01).
- **Attributes:** Product version (R); Build (R); Licensee name (R); Deployment mode (R: licensee-operated or hosted); Installed at (R); Opt-in diagnostics enabled (R, default off).
- **Relationships:** one per installation; referenced by Upgrade Records and diagnostic exports.
- **Rules:** there is no licence-enforcement attribute, key or check (PLT-42, DH6); nothing here is transmitted anywhere (PLT-04).
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-01, PLT-05, PLT-42; A18. **Infrastructure.**

### P12 Upgrade Record
- **Purpose:** the history of version upgrades and rollbacks of this installation (PLT-02).
- **Attributes:** From version and To version (R); Started and finished at (R); Pre-upgrade backup (R, references P13); Outcome (R: succeeded, failed, rolled back); Performed by (R); Notes (O).
- **Relationships:** references one Backup and Restore Record; belongs to the Installation.
- **Rules:** an upgrade cannot start without a successful pre-upgrade backup (PLT-02, A18); rollback means restoring that backup with the previous version, and is recorded here.
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-02, PLT-01; A18. **Infrastructure.**

### P13 Backup and Restore Record
- **Purpose:** the register of backups, restores and restore tests, whole-installation or single-Organization (PLT-03, PLT-46).
- **Attributes:** Kind (R: backup, restore, restore test); Scope (R: whole installation, or one Organization); Organization (O); Started and finished at (R); Outcome (R); Content checksum (R); Includes files and audit data (R); Performed by (R).
- **Relationships:** optionally one Organization; referenced by Upgrade Records and Export Manifests.
- **Rules:** restoring one Organization does not touch any other (PLT-46); a restore that replaces tenant data is recorded and audited, never hidden, and is not described as a point-in-time rewind of shared data (Priya section 3); a failed checksum means nothing is applied; backups retain records already purged and this is stated in the operating documents (Walter section 8).
- **Tenant-owned:** No (platform-level; Organization optional). **Retention-governed:** No.
- **Trace:** PLT-03, PLT-46, PLT-02; A18. **Infrastructure.**

---

## 2. Identity and Access

### I1 User
- **Purpose:** a person (or shared-device operator) who signs in to one Organization (PLT-13, PLT-15).
- **Attributes:** Full name (R); Email (R, unique within Organization among active users); Employee or badge number (O, unique within Organization); Status (R: invited, active, deactivated); Deactivated at, by, reason (O); Primary Site (O); Time zone preference (O); Operator/driver user (R, yes/no); Display preferences (O, stored on the server, C1).
- **Relationships:** belongs to one Organization; has one Credential (optional for sign-in-by-federation-only users), many MFA Factors, Sessions, Role Assignments, Qualifications, Team memberships, Delegations, External Identity Links, IP Allow-List Entries, Notification Preferences; is the actor of Audit Events.
- **Rules:** deactivated, never deleted; a deactivated user cannot sign in, sessions end, but name and identifier still resolve in history and signatures (PLT-15, Walter section 4); reuse of an email by a different person never re-points history, because history keys on the identifier; invitation, role change and deactivation are audited; the last active administrator cannot be removed or deactivated, and nobody grants themselves a role (Walter 10); personal-data minimization on request is a counsel question and not decided here (A7 amendment).
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-13, PLT-15, PLT-16, PLT-18, PLT-53; D6, A10.

### I2 Invitation
- **Purpose:** the controlled invitation of a person to create an account (PLT-15 "invitations").
- **Attributes:** Email (R); Invited by (R); Intended Roles and Sites (R); Issued at and Expires at (R); Status (R: pending, accepted, expired, withdrawn); Token (R, secret, single-use).
- **Relationships:** belongs to one Organization; results in zero or one User; inviter is a User.
- **Rules:** single-use and short-lived; the first-administrator invitation comes from provisioning (P5) or the one-time bootstrap (A18); acceptance, expiry and withdrawal are audited.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-15, PLT-44; A10, A18.

### I3 Credential
- **Purpose:** how a principal (User or Operator) proves who they are with a password (PLT-13).
- **Attributes:** Principal (R, one User or Operator); Password verifier (R, secret); Password set at (R); Previous verifiers retained for the uniqueness rule (R, secret); Failed attempts since last success (R); Locked until (O); Must change at next sign-in (R).
- **Relationships:** belongs to one User or Operator; complemented by MFA Factors and Recovery Codes.
- **Rules:** passwords are never stored or logged in readable form; the policy of P9 applies (length, uniqueness, aging, breached-or-common list checked offline with no outside call, PLT-04); lockout is progressive and temporary, alerts an administrator, and never permanently locks the last active administrator without an audited break-glass path (Priya risk 7 and 8); a password reset invalidates sessions.
- **Tenant-owned:** Yes (Operator credentials are platform-level). **Retention-governed:** No (events retained through audit).
- **Trace:** PLT-13, PLT-26, PLT-21; A10, D12.

### I4 Password Reset Request
- **Purpose:** a single-use, short-lived request to set a new password (PLT-13).
- **Attributes:** Principal (R); Requested at, Expires at (R); Used at (O); Requested from address (O); Token (R, secret).
- **Relationships:** belongs to one Credential owner.
- **Rules:** single-use; tokens never appear in logs or message bodies beyond the link (PLT-21, Priya section 5); use forces review of MFA state; every request and use is audited.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-13, PLT-21.

### I5 MFA Factor
- **Purpose:** a second proof of identity: an authenticator-app code or a passkey (PLT-13).
- **Attributes:** Principal (R); Kind (R: authenticator app, passkey); Label (R); Enrolled at (R); Verified at (R); Last used at (O); Active (R); Secret (R for authenticator app, secret).
- **Relationships:** belongs to one User or Operator; a passkey-kind factor has exactly one Passkey (I6); one User may have several Factors.
- **Rules:** a one-step time window only for authenticator codes; removing the only second factor is blocked (Priya GWT PLT-13); an MFA reset is an audited action by a different administrator; operators cannot sign in without a factor; operator/driver users are exempt from MFA by design only, documented and reversible (amendment on PLT-53, conflict with PLT-13 flagged by Priya and Rosalie).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-13, PLT-53; A10.

### I6 Passkey
- **Purpose:** a registered passkey (WebAuthn credential) used as a second factor or as sign-in (PLT-13; "Should-follow", A10 amendment).
- **Attributes:** MFA Factor (R); Public credential identifier (R, unique); Authenticator description (O); Registered at (R); Last used at (O); Use counter (R).
- **Relationships:** belongs to one MFA Factor of kind passkey.
- **Rules:** built if time permits behind the same identity abstraction; registration and removal audited; a User may hold several passkeys.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-13; A10.

### I7 Recovery Code
- **Purpose:** single-use codes that let a person back in after losing their second factor (PLT-13).
- **Attributes:** Principal (R); Code verifier (R, secret, shown to the person once); Issued at (R); Used at (O); Batch number (R).
- **Relationships:** belongs to one User or Operator; a batch of several codes is issued together.
- **Rules:** each code works once and its use is logged; issuing a new batch voids the old; codes are never retrievable after issue (Priya GWT PLT-13).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-13; A10.

### I8 Session
- **Purpose:** one period of authenticated use of the application (PLT-13, PLT-19; C7).
- **Attributes:** Principal (R); Kind (R: staff, operator/driver shared device, API); Started at, Last activity at (R); Idle expiry and absolute expiry (R); Device identifier and description (O); Source address (O); Ended at and ended reason (O: signed out, timed out, deactivated, role changed, revoked).
- **Relationships:** belongs to one User (or Operator) and one Organization; privileged actions in it carry its identifier in Audit Events.
- **Rules:** timeouts are configurable (P9, per-role override I9) and preceded by a warning with one-click extend (C7); deactivation, role change or tenant suspension ends the session on the next request (PLT-15, Priya); sessions are bound to the Organization and, for operator/driver, to the device; a session never grants more than the principal's effective permissions.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-13, PLT-19, PLT-53, PLT-26; C7, A10.

### I9 Role
- **Purpose:** a named bundle of permissions (PLT-16).
- **Attributes:** Name (R, unique within Organization); Description (O); Baseline (R: baseline or custom); Session timeout override (O); Status (R: active, retired).
- **Relationships:** belongs to one Organization; grants many Permissions (many-to-many; membership itself is business-visible but not a named entity); assigned through Role Assignments.
- **Rules:** baseline roles (WOM-41: Requester, Technician, Planner/Scheduler, Supervisor/Approver, Storeroom, Administrator, Read-only/Auditor) and the limited Operator and Driver role (PLT-53) are seeded and cannot be removed; custom roles are allowed from the start (DH4, A11); sign and approve permissions are separate from edit, and a configurable rule can stop the creator of a change from approving it (Walter section 4); the Operator and Driver role can never hold administer or export permissions (Priya section 2).
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-16, PLT-53, PLT-19; A11, DH4, WOM-41.

### I10 Permission
- **Purpose:** the system-defined catalog of what can be done: an action on an area of the product (PLT-16).
- **Attributes:** Area (R, e.g. assets, locations, users, audit, retention); Action (R: view, create, edit, approve, sign, close, export, administer); Description (R); Sensitive (R, yes/no).
- **Relationships:** granted by many Roles; evaluated against Site Scope.
- **Rules:** defined by the product, not editable by tenants; new areas arrive with later slices as additions only.
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-16; A11.

### I11 Role Assignment
- **Purpose:** the fact that a User holds a Role, with effective dates, so an auditor can ask "was he allowed then?" (PLT-16; Walter section 4).
- **Attributes:** User (R); Role (R); Site Scope (R, see I12); Effective from (R); Effective to (O); Granted by and reason (R); Revoked by and reason (O).
- **Relationships:** belongs to one User, one Role, one Site Scope.
- **Rules:** assignments are never overwritten - a change ends one assignment and starts another; no self-grant and no self-approval of a role change; the last administrator assignment cannot be ended; effective permissions at a past date are derived (D10); creation, change and ending are audited (PLT-15).
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-16, PLT-11, PLT-15, AST-26; A11.

### I12 Site Scope
- **Purpose:** the set of Sites over which a Role Assignment applies: all Sites of the Organization, or a named list (PLT-11, AST-26).
- **Attributes:** Applies to all Sites (R, yes/no); Listed Sites (O, repeating when not all).
- **Relationships:** belongs to one Role Assignment; refers to zero to many Sites.
- **Rules:** cross-site views are available only to permissions scoped to more than one Site; a user with no scope sees nothing; adding a Site does not widen a named-list scope.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with the assignment).
- **Trace:** PLT-11, PLT-16, AST-26.

### I13 Team
- **Purpose:** a group of Users used for assignment and for permissions (PLT-18).
- **Attributes:** Name (R, unique within Organization); Description (O); Site (O); Members (repeating: User, joined on, left on); Status (R: active, retired).
- **Relationships:** belongs to one Organization; has many Users (many-to-many with dates); may be the target of IP Allow-List Entries, and (later) of assignments.
- **Rules:** retired not deleted; membership changes are audited.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-18, PLT-19.

### I14 Qualification Type
- **Purpose:** the configurable list of certifications and competencies a person can hold (D6).
- **Attributes:** Name (R, unique within Organization); Issuer guidance (O); Requires expiry (R); Requires evidence (R); Status (R: active, retired).
- **Relationships:** has many Qualifications.
- **Rules:** empty library shipped; retired types remain on existing records.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-18; D6.

### I15 Qualification
- **Purpose:** a record that a person holds a qualification (PLT-18, D6).
- **Attributes:** User (R); Qualification Type (R); Certificate or evidence number (O); Evidence file (O); Issuer (O); Issued on (O); Expires on (O); Verified by and verified on (O); Status (R: valid, expired, revoked).
- **Relationships:** belongs to one User and one Qualification Type; evidence is a File Object.
- **Rules:** warning only at assignment, never a block (D6); a warning that was overridden is logged for later review; expiry status is computed (D6 derived list), never auto-deleted; edits keep history through audit.
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-18; D6.

### I16 Delegation
- **Purpose:** an approver names a delegate for a period (PLT-17).
- **Attributes:** Delegator (R, User); Delegate (R, User); Starts on and Ends on (R); Scope (R: which approvals); Reason (O); Revoked at (O).
- **Relationships:** between two Users of one Organization.
- **Rules:** logged on creation, use and revocation; a delegate cannot approve their own work; delegation does not exceed the delegator's own permissions; ends automatically.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-17.

### I17 Service Account
- **Purpose:** a non-human identity for integrations (PLT-20).
- **Attributes:** Name (R, unique within Organization); Purpose (O); Owner User (R); Status (R: active, disabled); Permissions (R, a scoped set).
- **Relationships:** has many API Keys; owned by one User.
- **Rules:** stops when its owner is deactivated (Priya GWT PLT-20); acts only within scoped permissions; its actions are Audit Events with actor kind "service".
- **Tenant-owned:** Yes. **Retention-governed:** Yes (API key and service account events).
- **Trace:** PLT-20; A10, A11.

### I18 API Key
- **Purpose:** a revocable secret used to call the API (PLT-20).
- **Attributes:** Service Account or User (R); Label (R); Key verifier (R, secret, shown once at creation); Scopes (R); Issued at and Expires at (R); Last used at (O); Revoked at and reason (O).
- **Relationships:** belongs to one Service Account.
- **Rules:** expiry has no grace; revocation takes effect within a stated short interval; the key is accepted only in a request header, never a web address (PLT-21); scoped to one Organization; creation, use of a denied scope, and revocation are audited.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (API key events).
- **Trace:** PLT-20, PLT-21; A10.

### I19 Badge Token
- **Purpose:** the revocable badge or QR credential, with a PIN, by which an operator or driver signs in on a shared or personal device (PLT-53; DR2, DE6).
- **Attributes:** User (R); Token (R, opaque, secret, encoded in the badge QR - never a bare user identifier); PIN verifier (R, secret); Issued at (R); Device binding (O); Failed PIN attempts (R); Locked until (O); Revoked at and reason (O).
- **Relationships:** belongs to one User holding the Operator and Driver role.
- **Rules:** PIN rate-limited per user and per device, with lockout, audit and a supervisor notice (Rosalie GWT PLT-53); weak PINs refused (repeated digits, 1234); a revoked badge is refused; the session it opens is limited to inspect and report functions for the user's Sites and has a short idle timeout; badge sign-in alone does not satisfy a signature requirement (MOB-18 hook).
- **Tenant-owned:** Yes. **Retention-governed:** Yes (credential events).
- **Trace:** PLT-53; DR2, A10 amendment.

### I20 IP Allow-List Entry
- **Purpose:** an address range from which a User or Team may sign in (PLT-19).
- **Attributes:** Applies to (R: User or Team); Address range (R); Description (O); Active (R).
- **Relationships:** belongs to a User or a Team.
- **Rules:** optional; when a User or Team has any active entry, sign-in from elsewhere is refused and audited; the last administrator cannot be locked out by an allow-list (break-glass).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-19, PLT-26.

### I21 Identity Provider Configuration
- **Purpose:** an Organization's single-sign-on provider (PLT-14, PLT-45).
- **Attributes:** Name (R); Protocol (R: OpenID Connect built; SAML 2.0 designed, deferred - amendment A10); Issuer and endpoints (R); Client identifier (R); Client secret (R, secret); Claim mappings (O); Enabled (R); Allow local sign-in also (R).
- **Relationships:** belongs to one Organization; has many External Identity Links.
- **Rules:** the only outbound identity call is to the endpoint the licensee configured (PLT-04); disabling SSO never removes local break-glass administrators.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-14, PLT-45, PLT-04; A10.

### I22 External Identity Link
- **Purpose:** ties a User to their identity at an external provider (PLT-14).
- **Attributes:** User (R); Provider (R); External subject identifier (R, unique within provider); Linked at (R); Last sign-in (O).
- **Relationships:** belongs to one User and one Identity Provider Configuration.
- **Rules:** linking and unlinking audited; an external identity maps to at most one User per Organization; MFA is satisfied by the provider only if the Organization's policy says so.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-14; A10.

---

## 3. Audit and Records

### A1 Audit Event
- **Purpose:** the append-only record of who did what, when, with old and new values, written in the same unit of work as the change (PLT-22; Walter section 1).
- **Attributes:** Sequence number within Organization (R); Organization (R); Site (O); Actor (R); Actor kind (R: user, service account, system job, operator, AI); Actor name and role snapshot at the time (R); Occurred at, server clock (R); Occurred at, device clock, device identifier and offset (O); Synced at (O); Action (R: create, update, status change, sign, export, delete attempt denied, sign-in, permission change, hold placed or released, purge, and so on); Entity type and entity identifier (R); Field name (O); Old value and new value (O, secrets redacted, file bytes replaced by a file hash); Reason (R where the requirement demands one); Request identifier, client operation key, session identifier, source address, source (UI, API, import batch, migration) (R/O); Previous hash and own hash (R, chain); **Reserved provenance for AI** (O, empty in S1): origin (human, AI-suggested, AI-drafted), model and version, suggestion reference, approving user, approved at (AIF-04); **Reserved signature fields** (O): signer, meaning, time, record-version hash (WOM-51 hook).
- **Relationships:** refers by type and identifier to any entity; chained to the previous event of the Organization; sealed by Audit Chain Seals (A2); exported through Export Manifests.
- **Rules:** insert-only - the application's database role cannot change or remove an audit row, and a denied attempt is itself recorded elsewhere; if the audit write fails the business change is rolled back; the actor's name snapshot survives later renames and deactivation; old and new business values are never redacted, secrets always are (Walter 8); failed sign-ins, permission-denied events and administrator changes are recorded as Audit Events and are reportable (PLT-26); audit rows are retained at least as long as the record they describe, retired by detach-and-archive, never by user delete; an offboarded tenant's audit rows are exported before any purge; the operator sees no tenant audit without a Support Grant; the stated gap that a database administrator with owner rights could tamper is carried to the Technical Architecture (amendment A7).
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-22, PLT-26, PLT-24, PLT-15, PLT-23; A7, 21 CFR 11.10(e) lens, AIF-04.

### A2 Audit Chain Seal
- **Purpose:** the daily sealed head of an Organization's hash chain, so quiet deletion from the middle is detectable (PLT-22; Walter section 1, amendment A7).
- **Attributes:** Organization (R); Seal date (R); First and last sequence number covered (R); Head hash (R); Sealed at (R); Last verified at (O); Verification result (O: intact, break found, with position).
- **Relationships:** covers a range of Audit Events of one Organization; verification result is quoted in Export Manifests.
- **Rules:** a verification command and a nightly job re-compute the chain; a break is raised as an alert and a Background Job Record failure; seals are append-only; no external notarization in S1.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with audit rows).
- **Trace:** PLT-22, PLT-24; A7.

### A3 Record Type
- **Purpose:** the system-defined catalog of kinds of record that retention can govern, each with the event that starts its retention clock (PLT-23, WOM-49).
- **Attributes:** Name (R, unique); Owning module (R); Retention trigger event (R: created, closed, cancelled, retired, left control, and so on); Retention-governed (R); Description (R).
- **Relationships:** referenced by Retention Policies, Retention Stamps, Legal Holds and Purge Policies.
- **Rules:** S1 registers the types in the amendment A8 list; later slices register more as additions; the trigger concept exists even though no trigger records exist in S1 (Walter section 2).
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-23; A8, D10, WOM-49.

### A4 Retention Policy
- **Purpose:** versioned data stating how long a Record Type is kept, with its basis and citation (PLT-23, PLT-37, A8).
- **Attributes:** Record Type (R); Period value and unit (R); Trigger event (R); Basis (R: regulation, contract, company policy); Source citation (R for regulatory); Version (R); Effective from and to (R/O); Scope (R: platform default, pack default, Organization override); Approved by (R for Organization override).
- **Relationships:** applies to one Record Type; supplied by a Pack Content Version or by the Organization; evaluated to produce Retention Stamps.
- **Rules:** a change creates a new version, never edits one; the longest applicable rule wins (D10); an Organization override may lengthen but not shorten a regulatory default; regulatory numbers are data with citation and dates, never code (PLT-37, domain ruling).
- **Tenant-owned:** Yes for Organization overrides; platform and pack defaults carry no Organization. **Retention-governed:** Yes (policy history).
- **Trace:** PLT-23, PLT-37; A8, A9, D10.

### A5 Retention Stamp
- **Purpose:** the retain-until date placed on a governed record when its retention clock starts, so a later shorter rule cannot shrink it (A8 amendment).
- **Attributes:** Record Type and record identifier (R); Organization (R); Trigger occurred at (R); Policy version applied (R); Retain until (R); Status (R: running, eligible and kept, held, purged); Stamped at (R).
- **Relationships:** belongs to one governed record; derived from one Retention Policy version; blocked by Legal Holds; consumed by Purge Records.
- **Rules:** never shortened after stamping; after expiry the engine only marks "eligible, kept" (D10a); a hold prevents any purge; stamping happens at creation or at the trigger event.
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-23, AST-16; A8, D10.

### A6 Legal Hold
- **Purpose:** a freeze that prevents purge of the records it covers regardless of expiry (PLT-23).
- **Attributes:** Organization (R); Scope (R: one record, an asset, a record type and date range, or a user); Scope target (R); Reason (R); Placed by and placed at (R); Released by, released at and release reason (O).
- **Relationships:** reaches Retention Stamps by scope; may cover deactivated Users and retired Assets.
- **Rules:** a hold beats expiry; placing and releasing need a specific permission and a reason and are audited; a hold placed after expiry but before purge blocks the purge (Walter exception 4).
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-23, PLT-47; A8, D10.

### A7 Purge Policy
- **Purpose:** a customer's approved, previewed decision to purge expired records of a type, the only route to purge (D10a, A8 amendment).
- **Attributes:** Organization (R); Record Type (R); Criteria (R); Approved by and approved at (R); Status (R: draft, approved, suspended, withdrawn); Preview result - counts from the dry run (R before approval).
- **Relationships:** drives Purge Records; applies to expired, unheld Retention Stamps only.
- **Rules:** none exists by default, so nothing is ever purged by default; approval requires a named role and a preview; it cannot cover held or unexpired records.
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-23, PLT-47; A8, D10a.

### A8 Purge Record
- **Purpose:** the permanent record that a purge occurred (PLT-23, PLT-47).
- **Attributes:** Organization (R); Purge Policy (R); Record Type (R); Count purged (R); Rule version (R); Approved by (R); Executed by and executed at (R); Manifest hash (R); Dry run reference (R).
- **Relationships:** produced from one Purge Policy; summarized in the platform ledger by a Tenant Lifecycle Event (P6) without tenant content.
- **Rules:** a purge is never silent; it is itself an Audit Event; held or unexpired records are refused; backups may still contain purged records and the operating documents say so.
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-23, PLT-47; A8.

### A9 Export Manifest
- **Purpose:** the record of an export: who, when, what scope, how verified (PLT-24, PLT-41, PLT-46).
- **Attributes:** Organization (R); Export kind (R: single record with audit trail, tenant full export, audit packet, diagnostic bundle); Scope (R); Requested by (R); Requested at, completed at (R); Schema version (R); Row and file counts (R); File hashes (R); Formats (R: readable and electronic); Audit chain verification result quoted (O); Retention status of included records (O); Delivered to (O).
- **Relationships:** belongs to one Organization; the export itself is an Audit Event; the produced file is a File Object.
- **Rules:** requires the export permission; cross-organization or unpermitted attempts are refused and logged; a full export includes files with hashes, audit data, signatures, holds and retention status, and restores into an empty environment (PLT-46); a diagnostic bundle excludes sensitive data (PLT-05, PLT-21).
- **Tenant-owned:** Yes. **Retention-governed:** Yes.
- **Trace:** PLT-24, PLT-41, PLT-46, PLT-47, PLT-05; A7, A8, DG4.

---

## 4. Configuration and Rules

### C1 Configuration List
- **Purpose:** a named, admin-editable list of choices - statuses, priorities, types, reasons, categories, units of measure - held as data (PLT-36).
- **Attributes:** Kind (R: status, priority, type, reason, category, unit of measure); Owning area (R: asset, location, document, transfer, meter, and later work order and others); Name (R, unique within Organization and area); Locked system list (R: yes for lists whose members have program meaning).
- **Relationships:** contains many Configuration List Values; referenced by Assets, Status Events, Documents, Meters, Transfers and others.
- **Rules:** in S1 the seeded lists are asset status (fixed members: in service, out of service, standby, retired, disposed - AST-15), out-of-service reason, retirement reason, transfer reason, document category, meter unit, data-quality kind; work order lists arrive with S2; changes are Configuration Changes.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-36, AST-15, AST-22, AST-17, AST-19; DC4, WOM-47 hook.

### C2 Configuration List Value
- **Purpose:** one choice within a Configuration List.
- **Attributes:** List (R); Code (R, unique within list); Label (R); Meaning flags (O: e.g. terminal, requires reason); Sort order (R); Active (R); System-defined (R).
- **Relationships:** belongs to one list; referenced by records (records keep the value even after it is made inactive).
- **Rules:** system-defined values with program meaning (e.g. disposed is terminal) cannot be removed or have the meaning changed; values are made inactive, never deleted, while any record uses them; a unit of measure on a Meter is fixed once readings exist.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-36, AST-15, AST-22.

### C3 Custom Field Definition
- **Purpose:** an admin-defined extra field on an entity type, optionally scoped to an Asset Class (PLT-36, AST-09).
- **Attributes:** Applies to (R: asset, location, and later others); Asset Class (O); Label (R); Data kind (R: text, number, date, yes/no, choice); Choices (O); Required (R); Help text (O); Active (R); Sort order (R).
- **Relationships:** referenced by Class Default Fields (L5) and Custom Field Values (C4).
- **Rules:** the data kind cannot change once values exist; fields are deactivated, not deleted; regulatory facts the product itself needs are never modelled as custom fields.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-36, AST-09.

### C4 Custom Field Value
- **Purpose:** the value of a Custom Field Definition on one record.
- **Attributes:** Definition (R); Record type and record identifier (R); Value (R); Entered by and at (R).
- **Relationships:** belongs to one Custom Field Definition and one record.
- **Rules:** changes are field-level audit events; the value follows the retention of its record.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with its record).
- **Trace:** PLT-36, AST-09.

### C5 Numbering Sequence
- **Purpose:** configurable numbering for records that show a human-readable number (PLT-36); in S1 used for the asset short code series and the import batch number.
- **Attributes:** Name (R); Applies to (R); Prefix (O); Next number (R); Digits (R); Restart rule (R: never, yearly); Scope (R: Organization or Site).
- **Relationships:** consumed by the entity it numbers.
- **Rules:** numbers are never reused; assignment is gap-tolerant but never duplicate; changing the prefix affects only future numbers.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-36, AST-24 (short code), AST-08 (batch number).

### C6 Configuration Change
- **Purpose:** the admin-visible log entry for a change to configuration, carrying the administrator's note and pointing to the field-level audit event (PLT-36 "changed by an admin with a change log").
- **Attributes:** Configuration item type and identifier (R); Change summary (R); Reason or note (O); Changed by and at (R); Audit Event (R).
- **Relationships:** belongs to one Organization; references one Audit Event.
- **Rules:** field-level old and new values live only in the Audit Event, so there is one truth; the list view for administrators is built from these entries.
- **Tenant-owned:** Yes. **Retention-governed:** No (the Audit Event is governed).
- **Trace:** PLT-36, PLT-26, PLT-45.

### C7 Rule Set
- **Purpose:** a named, versioned group of rule values (thresholds, intervals, deadline-clock parameters) held as data (PLT-37, A9).
- **Attributes:** Name (R); Owner pack or platform (R); Version (R); Source citation (R for regulatory); Effective from and to (R/O); Status (R: draft, approved, superseded); Approved by and at (R when approved).
- **Relationships:** supplied by a Pack Content Version (C10) or the platform; has many Rule Values; a new version supersedes the prior.
- **Rules:** lookups take an as-of date; versions are never edited once approved; no regulatory number lives in code (domain ruling, PLT-37); calculations that data alone cannot express are named code extension points, with the data still versioned (panel review R-14).
- **Tenant-owned:** Yes for Organization-held; pack rule sets are system content. **Retention-governed:** No.
- **Trace:** PLT-37; A9.

### C8 Rule Value
- **Purpose:** one typed value inside a Rule Set.
- **Attributes:** Rule Set (R); Key (R, unique within the set); Value (R); Unit (O); Citation (O); Effective from and to (O).
- **Relationships:** belongs to one Rule Set.
- **Rules:** inherits the set's version and approval; as-of lookups return the value effective on the date asked.
- **Tenant-owned:** Yes (follows its Rule Set). **Retention-governed:** No.
- **Trace:** PLT-37; A9.

### C9 Pack
- **Purpose:** an installed industry pack or the core, identified so it can be switched and versioned (D9, PLT-12, PLT-37).
- **Attributes:** Code (R, unique: core, safety, food, regulated records, fleet, HVAC and refrigerant, healthcare); Name (R); Installed version (R); Extension assembly name (O); Status (R: installed, disabled).
- **Relationships:** has many Pack Content Versions, Pack Flag Definitions and Pack Switches.
- **Rules:** loaded from a configured folder at start (A9); no pack calls out to the internet; in S1 only the core is populated; pack content is empty for the other packs until their slices.
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-12, PLT-37; A9, D9.

### C10 Pack Content Version
- **Purpose:** one version of a pack's data content: inspection templates, deadline clocks, retention defaults, thresholds (PLT-37).
- **Attributes:** Pack (R); Version (R); Source citation (R); Effective from and to (R/O); Released on (R); Status (R: available, active, superseded); Contents summary (R).
- **Relationships:** belongs to one Pack; contributes Rule Sets and default Retention Policies; may be activated per Organization.
- **Rules:** can be updated without a code release; versions are additive; activating a new version never alters records created under an older one.
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-37, PLT-12; A9.

### C11 Notification Type
- **Purpose:** the system-defined catalog of events that can notify (PLT-27).
- **Attributes:** Code (R, unique); Name (R); Default channels (R: in-app, email); Emergency (R: overrides quiet hours); Owner module (R); Default template (R).
- **Relationships:** has Notification Templates, Preferences, Escalation Rules, Notifications.
- **Rules:** S1 types: import finished, background job failed, warranty expiring, qualification expiring, account events (invitation, reset, lockout), audit chain break; modules own events (WOM-33 and others define events only; PLT-27 owns the service).
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** PLT-27; overlap table (PLT-27 owner).

### C12 Notification Template
- **Purpose:** the wording of a message for a type and channel (PLT-27, PLT-45).
- **Attributes:** Notification Type (R); Channel (R); Subject and body with named placeholders (R); Language (R: English); Organization override (O); Version (R); Active (R).
- **Relationships:** belongs to one Notification Type; optionally overridden per Organization.
- **Rules:** plain text, no remote images or outside links (PLT-04); secrets and tokens never in bodies beyond single-use links; overrides are Configuration Changes.
- **Tenant-owned:** Yes for overrides; defaults are system content. **Retention-governed:** No.
- **Trace:** PLT-27, PLT-45; A14.

### C13 Notification Preference
- **Purpose:** a user's choice of channels and quiet hours per Notification Type (PLT-27).
- **Attributes:** User (R); Notification Type (R); Channels on (R); Quiet hours start and end and days (O); Digest (O).
- **Relationships:** belongs to one User and one Notification Type.
- **Rules:** emergency types override quiet hours; stored on the server (C1); defaults come from the Organization.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-27; C1.

### C14 Escalation Rule
- **Purpose:** what happens if a notification is not acknowledged (PLT-27 "escalation rules").
- **Attributes:** Notification Type (R); Wait period (R); Escalate to (R: Role, Team or User); Repeat limit (R); Active (R).
- **Relationships:** belongs to one Notification Type; targets a Role, Team or User.
- **Rules:** escalations are Notifications and are logged; they never bypass the permission to see the subject.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-27.

### C15 Notification
- **Purpose:** a message addressed to one user: the in-app item and the source for email (PLT-27).
- **Attributes:** Recipient (R); Notification Type (R); Subject and body as sent (R); Subject record type and identifier (O); Created at (R); Read at (O); Acknowledged at (O); Emergency (R).
- **Relationships:** produces zero to many Outbox Messages and Delivery Log Entries.
- **Rules:** shows only data the recipient may see; in-app and email only in S1, push is a 1b item (A14).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-27, PLT-06 (failure alerts), AST-21 (warranty alert).

### C16 Delivery Log Entry
- **Purpose:** the outcome of each delivery attempt (PLT-27 "delivery log", PLT-28).
- **Attributes:** Notification (R); Channel (R); Attempted at (R); Outcome (R: sent, deferred, failed, bounced); Failure reason (O); Recipient address (R).
- **Relationships:** belongs to one Notification and one Outbox Message.
- **Rules:** a mail test-send writes an entry; bounces are handled manually in 1a; entries do not contain message secrets.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (recommended by Walter section 2; Orchestrator may strike).
- **Trace:** PLT-27, PLT-28; A14.

### C17 Outbox Message
- **Purpose:** a message waiting to be sent, with retry state, so no change and no notification is lost (PLT-27, PLT-06).
- **Attributes:** Notification (R); Channel (R); Status (R: pending, sending, sent, retrying, dead); Attempts (R); Next attempt at (O); Last error (O).
- **Relationships:** belongs to one Notification; produces Delivery Log Entries; processed by Background Job Records.
- **Rules:** retry with growing delay; a dead message raises an administrator alert (PLT-06); sends only through the Organization's configured mail server (PLT-28, PLT-04); per-Organization rate limits apply (PLT-49).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** PLT-27, PLT-28, PLT-06, PLT-04; A14.

### C18 Background Job Record
- **Purpose:** the monitor of unattended work: imports, notification delivery, audit chain verification, retention marking, later PM generation and sync (PLT-06).
- **Attributes:** Organization (O, platform jobs have none); Job kind (R); Status (R: queued, running, succeeded, failed, cancelled); Queued, started, finished at (R/O); Attempts (R); Failure detail (O); Related record (O).
- **Relationships:** optionally belongs to an Organization; references what it processed (Import Batch, Outbox Message, Audit Chain Seal).
- **Rules:** failures alert an administrator (PLT-06); a job without an Organization context sees nothing and fails closed (A3); queue fairness across Organizations is enforced by Tenant Limits (PLT-49).
- **Tenant-owned:** Yes (platform jobs excepted). **Retention-governed:** No.
- **Trace:** PLT-06, PLT-49; A1, A3.

---

## 5. Locations and Assets

### L1 Location Node Type
- **Purpose:** the licensee's own labels for levels of the location tree - site, building, floor or area, room - rather than fixed levels (AST-01).
- **Attributes:** Name (R, unique within Organization); Level guidance (O); Allowed parent types (O); Is root type (R: only the site type); Active (R).
- **Relationships:** typed on many Location Nodes.
- **Rules:** depth is set by the licensee and unlimited, with a soft warning above about eight levels (Anil section 1); a type in use is made inactive, never deleted.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-01; DC1, A23.

### L2 Location Node
- **Purpose:** one place in the location tree: a Site at the root, then buildings, floors, rooms (AST-01).
- **Attributes:** Name (R); Short code (O, unique within parent); Node type (R); Parent location (O for a root only); Description (O); Status (R: active, closed); Custom field values (O); External key (O, unique within Organization - for import).
- **Relationships:** belongs to a Location Node Type; has one parent and many children; a root node has one Site profile (P2); holds many Assets.
- **Rules:** every Asset has a Location; a cycle is rejected (a node cannot be placed under its own descendant); moving a node moves its subtree as one action with one audit event and records a Location Move; history keeps the location at the time, an event never changes retroactively (Anil section 3); locations are closed, never deleted; the ancestor-descendant relation is maintained for fast roll-up (physical, see section 8) and roll-ups can be requested for the current tree (default) or as at an event.
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-01, AST-03, AST-04, AST-08, PLT-11; A23, DC1, D10.

### L3 Location Move
- **Purpose:** the dated record that a location node was moved to a new parent (AST-01 history).
- **Attributes:** Location Node (R); Previous parent (R); New parent (R); Moved at (R); Moved by (R); Reason (R); Assets affected count (O).
- **Relationships:** belongs to one Location Node; a source for the asset timeline.
- **Rules:** one record for the subtree root, not one per descendant; a move that crosses Sites requires the permission on both Sites.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with locations). **[OR]**
- **Trace:** AST-01, AST-25; A23.

### L4 Asset Class
- **Purpose:** a category of equipment that defines default fields, a naming convention and criticality; the product ships an empty class library (AST-09, DC4).
- **Attributes:** Name (R, unique within Organization); Description (O); Naming convention (O); Default Criticality Level (O); Default downtime cost rate (O); Parent class (O); Status (R: active, retired).
- **Relationships:** has many Assets, Class Default Fields, Documents; hooks (not S1): checklists, PM sets, failure-mode lists defined by later slices.
- **Rules:** retired, not deleted, while in use (Anil scenario 10); the naming convention drives duplicate warnings (AST-06); a class does not force fields at field creation - strict checks live in admin and import (Rosalie, section 7).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-09, AST-06, AST-10, AST-29; DC3, DC4.

### L5 Class Default Field
- **Purpose:** a default or required field defined on an Asset Class (AST-09 "default fields").
- **Attributes:** Asset Class (R); Custom Field Definition (R); Default value (O); Required for assets of this class (R).
- **Relationships:** links an Asset Class to a Custom Field Definition.
- **Rules:** defaults apply at creation only and never overwrite existing values; required fields are enforced in admin and import, and flagged as "needs completion" in quick field creation.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-09, PLT-36.

### L6 Criticality Scale
- **Purpose:** the Organization's list of criticality levels (default A, B, C) (AST-10).
- **Attributes:** Name (R); Default scale (R); Status (R: active, retired).
- **Relationships:** has many Criticality Levels; one scale is the default for the Organization.
- **Rules:** editing a scale that assets use never strands them - a level in use cannot be removed (Anil scenario 10).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-10; DC2.

### L7 Criticality Level
- **Purpose:** one level with the consequence of failure written beside it (AST-10).
- **Attributes:** Scale (R); Label (R, e.g. A); Rank (R); Consequence of failure (R, written text); Drives (O: priority, PM and spare-part stocking rules, hooks for later slices); Active (R).
- **Relationships:** belongs to one Scale; assigned to Assets and Asset Classes (the asset stores the level, not the letter).
- **Rules:** consequence text is required; relabelling does not alter assets' level.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-10; DC2.

### L8 Pack Flag Definition
- **Purpose:** a registered flag an Asset can carry, owned by a pack: process-critical, life-safety, food-contact, lockout required, permit required, authorized-repair only (AST-12).
- **Attributes:** Code (R, unique); Name (R); Meaning (R); Source citation (O); Pack (R); Active (R).
- **Relationships:** belongs to a Pack; used by Asset Pack Flags.
- **Rules:** content is pack data, not code; flags are optional and independent of criticality; a flag whose pack is off is hidden but retained.
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** AST-12, PLT-12; D9, A9.

### L9 Asset
- **Purpose:** a piece of equipment the Organization maintains, from system down to component (AST-02, AST-05).
- **Attributes:** Permanent system identifier (R, never changes); Permanent short code (R, unique within Organization, printed on labels); Tag (R, editable, unique within Organization among non-retired assets after trimming and case-folding); Name (R); Description (O); Asset Class (R); Location (R); Parent asset (O); Manufacturer, Model, Serial number (O, separate fields; serial warn-only); Criticality Level (O); Safety-critical flag (R, yes/no, independent of criticality); Status (R); Install date, Purchase date, Purchase cost, Replacement asset value (O); Supplier name (O, free text; a vendor link arrives with S4); Catch-all asset (R, yes/no); Needs completion (R, yes/no); Retirement date, reason, by (O); Disposal date, method, value (O); External key (O, unique within Organization); Custom field values (O).
- **Relationships:** belongs to one Asset Class and one Location; may have one parent Asset and many children; has many Status Events, Tag Histories, Pack Flags, Documents, Warranties, BOM Lines, Meters, Transfers, Label Print Records, Downtime Cost Rates, Data Quality Items, and Edit Restrictions; the owner of Work Orders and PM schedules (later slices).
- **Rules:** retire, never delete - no delete action exists, the retired asset stays searchable and exportable, PMs are suspended and new work orders are refused except an administrator closeout (AST-16, D10); retire is blocked while active children exist unless they are retired or re-parented in the same action; a parent cycle is refused; the parent need not be in the same location, with a warning when it differs; moving a parent asks whether children follow (default yes); disposed is terminal, a retired asset may be reactivated by a status event; the tag is freed for reuse only on retire, and old tags remain searchable (L13); serial duplicates and name similarity within location and class warn and never block (AST-06); a catch-all asset may only be created by an administrator and is reported as a data-quality item (AST-07); a quick-created asset (name, location, photo) is flagged "needs completion" rather than refused (Rosalie, assumption noted in section 9); the QR label carries the short code, not the tag; cost fields hold values only, no depreciation (AST-18, DC5).
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-02, AST-03, AST-04, AST-05, AST-06, AST-07, AST-10, AST-11, AST-15, AST-16, AST-18; DC1, DC3, A4, A5, A23, D10.

### L10 Asset Pack Flag
- **Purpose:** the fact that an asset carries a pack flag (AST-12).
- **Attributes:** Asset (R); Pack Flag Definition (R); Set by and at (R); Note (O); Cleared at (O).
- **Relationships:** between one Asset and one Pack Flag Definition.
- **Rules:** setting and clearing are audited; the flags may require different qualified approvers in later slices.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with assets). **[OR]**
- **Trace:** AST-12.

### L11 Asset Status Event
- **Purpose:** a change of an asset's status, with reason and effective time; the basis of status history and of derived downtime (AST-15, AST-16).
- **Attributes:** Asset (R); From status and To status (R); Reason (R when going out of service, retiring, or reactivating; from a configurable list plus free text); Effective at (R, may be back-dated with a reason); Recorded at (R, server clock, cannot be back-dated); Changed by (R); Return-to-service sign-off reference (O, WOM-47 hook); Location at the time (R).
- **Relationships:** belongs to one Asset; source for the timeline and for downtime.
- **Rules:** out-of-service without a reason is refused; the out-of-service event carries the start and the return-to-service event the end - downtime is derived from the pair, never typed twice; a second out-of-service while out of service is a reason change, not a new interval; open intervals are legal; back-dating requires a reason and is audited; events are never edited, only superseded (amendment, Anil section 5).
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-15, AST-16, AST-25; WOM-47 hook, D2a hook, D10.

### L12 Asset Transfer
- **Purpose:** moving an asset between locations or sites, with approval, reason and history, including rotating spares (AST-17).
- **Attributes:** Asset (R); From location and To location (R); Reason (R); Requested by and at (R); Approver and decision (R/O); Decided at (O); Effective at (O); Status (R: requested, approved, rejected, completed, cancelled); Children follow (R, default yes).
- **Relationships:** belongs to one Asset; references two Location Nodes.
- **Rules:** the asset's location changes on completion and not before; approval cannot be by the requester; a transfer across Sites needs permission on both; history keeps the location at the time; a completed transfer is never edited, corrected only by a further transfer.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with assets). **[OR]**
- **Trace:** AST-17, AST-25; A23.

### L13 Asset Tag History
- **Purpose:** every tag an asset has carried, so an old nameplate or label still resolves (AST-05).
- **Attributes:** Asset (R); Tag (R); Valid from and Valid to (R/O); Changed by and reason (R).
- **Relationships:** belongs to one Asset.
- **Rules:** old tags remain searchable; a tag in history of a retired asset cannot be silently reassigned; the current tag is the one without an end date.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with assets). **[OR]**
- **Trace:** AST-05, AST-04; Anil section 2.

### L14 Asset Edit Restriction
- **Purpose:** limits editing of selected assets (for example safety systems) to named roles (AST-26).
- **Attributes:** Applies to (R: one Asset, an Asset Class, or a Location subtree); Restricted to Roles (R, repeating); Reason (O); Active (R).
- **Relationships:** refers to Assets, Classes or Locations and to Roles.
- **Rules:** view access is unaffected, edit and retire are restricted; creation and removal audited; combined with Site Scope.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-26, PLT-16.

### L15 Label Format
- **Purpose:** a configured layout for printed labels: sheet grids and label-printer sizes (AST-24, PLT-38).
- **Attributes:** Name (R); Kind (R: sheet, label printer); Page or label size in millimetres (R); Grid columns and rows (O); Code kind (R: QR, Code 128); Fields printed (R: code, tag, name, location, licensee name); Active (R).
- **Relationships:** used by Label Print Records.
- **Rules:** printing produces print-ready pages; a test-print alignment page exists; QR error correction and quiet zone follow the format; licensee name and logo come from P9.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-24, PLT-38; A16.

### L16 Label Print Record
- **Purpose:** that a label for an asset was printed or reprinted (AST-24).
- **Attributes:** Asset (R); Label Format (R); Code printed (R); Tag as printed (R); Printed by and at (R); Reprint reason (O); Copies (R).
- **Relationships:** belongs to one Asset and one Label Format.
- **Rules:** each print is an audit event; the old code stays valid after a reprint; a printed tag that differs from the current tag marks "reprint recommended" (Rosalie exception 10).
- **Tenant-owned:** Yes. **Retention-governed:** Yes (recommended by Walter; may be struck). **[OR]**
- **Trace:** AST-24.

### L17 Document
- **Purpose:** a manual, drawing, photo or procedure attached to an asset or class (AST-19).
- **Attributes:** Owner (R: one Asset or one Asset Class); Title (R); Category (R, from list); Current revision (R); Description (O); Status (R: current, archived); Offline availability wanted (O, 1b hook).
- **Relationships:** has many Document Revisions; belongs to an Asset or Asset Class; may be attached to a Warranty.
- **Rules:** archived, not deleted; the document owner of record is AST-19 for safety data sheets (overlap table, INV-04 hook); adding a document and a revision are timeline events.
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-19, AST-21, AST-25; A17, D10.

### L18 Document Revision
- **Purpose:** one revision of a Document, with its file (AST-19).
- **Attributes:** Document (R); Revision number (R); File (R); Revision note (O); Effective date (O); Uploaded by and at (R); Superseded at (O).
- **Relationships:** belongs to one Document; points to one File Object.
- **Rules:** earlier revisions remain readable; a revision is never edited, a correction is a new revision; the file hash is recorded (A17).
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-19, AST-25; A17.

### L19 Warranty
- **Purpose:** warranty coverage on an asset; several per asset (AST-21).
- **Attributes:** Asset (R); Provider (R); Start date and End date (R); Terms (O); Documents (O, linked Documents); Alert lead time in days (R); Status (derived: active, expiring, expired).
- **Relationships:** belongs to one Asset; links Documents; raises a Notification before expiry.
- **Rules:** multiple per asset; the alert is sent once per lead time and recorded as a Notification; expiry never deletes the record.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with assets). **[OR]**
- **Trace:** AST-21, AST-25, PLT-27.

### L20 BOM Line
- **Purpose:** a spare part expected for an asset or a model, shown read-only on the work order (AST-20; owner INV-06).
- **Attributes:** Asset (O) or Model reference - manufacturer and model (O) (exactly one); Part placeholder identifier (O, no link until S4); Part description (R, free text); Quantity (R); Note (O).
- **Relationships:** belongs to an Asset or a model; will link to a Part when S4 builds the parts master.
- **Rules:** no stock behaviour in S1; the part placeholder is not enforced as a reference; the line shows "none yet" until parts exist.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-20; INV-06 owner hook, amendment on BOM.

### L21 Meter
- **Purpose:** a measuring point on an asset (hours, miles, cycles, pressure, and so on) (AST-22; owner PMS-20).
- **Attributes:** Asset (R); Name (R, unique within asset); Kind (R: cumulative, gauge); Unit (R, from the unit list; fixed once readings exist); Source (R: manual, API, CSV, scan); Plausibility minimum, maximum and maximum rate (O, warn only); Status (R: active, replaced, retired); Current epoch (R).
- **Relationships:** belongs to one Asset; has many Meter Epochs and Meter Readings; later PM triggers read it (PMS-20).
- **Rules:** changing the unit means a new meter; no live sensor triggers in Phase 1, only imported readings and thresholds (DB5); current value is the latest observed reading, not the latest received.
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-22, PLT-34; A24, DB5.

### L22 Meter Epoch
- **Purpose:** one life of a physical meter, so a replacement continues the total (AST-22, A24).
- **Attributes:** Meter (R); Epoch number (R); Starting offset (R); Started at (R); Ended at (O); Reason for new epoch (R: replacement, rollover).
- **Relationships:** belongs to one Meter; contains Meter Readings.
- **Rules:** total life is the sum across epochs (derived); a replacement starts a new epoch rather than editing readings.
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-22; A24.

### L23 Meter Reading
- **Purpose:** one reading of a Meter (AST-22, PLT-34).
- **Attributes:** Meter (R); Epoch (R); Value (R, numeric); Observed at (R, device or source time); Received at (R, server); Source (R: manual, API, CSV, scan); Source reference (R, idempotency key); Entered by (R); Flags (O: decrease, conflict, future time); Flag reason (O); Supersedes (O, earlier reading); Import batch (O).
- **Relationships:** belongs to one Meter and Epoch; may come from an Import Batch.
- **Rules:** append-only - corrections are new superseding readings; repeating the same observed time and source reference returns the existing reading; the same observed time with a different value is stored as a conflict and flagged; out-of-order readings are inserted by observed time; a future observed time beyond a skew tolerance is rejected and flagged; a cumulative reading lower than the previous is flagged "decrease" and is not current until a reason (rollover, meter replaced, correction) is given; observed time drives reliability maths, received time drives sequence and audit.
- **Tenant-owned:** Yes. **Retention-governed:** Yes. **[OR]**
- **Trace:** AST-22, PLT-34, AST-08; A24, DB5.

### L24 Downtime Cost Rate
- **Purpose:** the customer's own cost per hour of downtime for an asset or class (AST-29).
- **Attributes:** Applies to (R: one Asset or one Asset Class); Rate per hour (R, USD); Effective from (R); Effective to (O); Entered by (R); Note (O).
- **Relationships:** belongs to an Asset or Asset Class; an asset rate overrides its class rate.
- **Rules:** always shown labelled as "the customer's figure"; changes create a new effective row, never overwrite; the product ships no default rate.
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-29, AST-23; panel review 1.

### L25 Data Quality Item
- **Purpose:** a recorded data-quality signal raised by a rule, so reporting can show it later (AST-06, AST-07; owner RPT-18, DG6).
- **Attributes:** Kind (R: duplicate serial, similar name, catch-all asset, tag reuse, missing field, import warning, meter decrease); Subject type and identifier (R); Detected at (R); Detected by (R: rule or user); Detail (O); Status (R: open, acknowledged with reason, resolved).
- **Relationships:** refers to an Asset, Location, Meter Reading or Import Row Result.
- **Rules:** warnings never block a technician in the field, they are recorded as data; strict blocking lives in admin and import; in S1 there is only the capture and the list, the dashboard is S5 (A15).
- **Tenant-owned:** Yes. **Retention-governed:** No.
- **Trace:** AST-06, AST-07, AST-08, AST-22; RPT-18 hook, DG6, A15.

---

## 6. Import and Files

### F1 Import Template
- **Purpose:** the system-defined description of a CSV layout for each importable kind (AST-08; owner PLT-31).
- **Attributes:** Target kind (R: asset classes, locations, assets, meters, meter readings); Version (R); Columns with required flag and meaning (R); Import order (R); Downloadable template file (R).
- **Relationships:** used by Import Batches.
- **Rules:** order is classes, then locations (parents before children, by path or external key), then assets, then meters; unknown columns are ignored with a warning; templates for later modules are added as new kinds (overlap table: PLT-31 owns the framework, other modules supply templates).
- **Tenant-owned:** No. **Retention-governed:** No.
- **Trace:** AST-08, PLT-34; PLT-31 hook, A17.

### F2 Import Batch
- **Purpose:** one upload, validated, previewed and committed or undone as a named unit (AST-08).
- **Attributes:** Batch number (R); Template (R); Source file (R, File Object); File hash (R); Mode (R: create only, update, with skip-bad-rows option); Status (R: uploaded, validated, dry run done, committed, rejected, undone); Row counts - total, accepted, unchanged, errors (R); Uploaded by and at (R); Committed by and at (O); Error report file (O).
- **Relationships:** has many Import Row Results; created records carry the batch reference; belongs to one Organization.
- **Rules:** the dry run runs the same logic as the commit and is rolled back, so they cannot disagree; all-or-nothing by default; the same file uploaded twice warns and creates nothing new; a committed batch can be undone only if nothing it created was since edited or used (any work order means no undo), otherwise the records are retired; one audit event for the batch plus field-level audit for overwritten fields with the batch reference; retention of the batch and its error report follows A8.
- **Tenant-owned:** Yes. **Retention-governed:** Yes. 
- **Trace:** AST-08, PLT-34, PLT-06; A17, Anil section 6, D10.

### F3 Import Row Result
- **Purpose:** the outcome of each row of a batch, including the staged raw values (AST-08).
- **Attributes:** Batch (R); Row number (R); Raw values (R); Outcome (R: created, updated, unchanged, error, skipped); Messages (O, reason per column); External key (O); Created or updated record type and identifier (O).
- **Relationships:** belongs to one Import Batch; refers to the record it produced; may raise Data Quality Items.
- **Rules:** the error report is the same CSV plus an error column so it can be fixed and re-uploaded; a row never half-applies; re-import by external key updates or reports unchanged, never duplicates.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (with the batch).
- **Trace:** AST-08, AST-06, PLT-34; A17.

### F4 File Object
- **Purpose:** a stored file: document revision, logo, qualification evidence, import source, export output (AST-19, PLT-38, PLT-41).
- **Attributes:** Original file name (R); Content type (R); Size (R); Hash (R); Storage location reference (R); Attached to record type and identifier (O); Uploaded by and at (R); Client file identifier (O, for resumable upload); Scan status (O, hook for a malware check); Status (R: stored, quarantined, retired).
- **Relationships:** referenced by Document Revisions, Qualifications, Import Batches, Tenant Configuration and Export Manifests.
- **Rules:** content types are allow-listed and size-limited; paths and cache keys include the Organization; files for a retention-governed record are retained with it (PLT-41); files are included in tenant export and backup with their hashes; storage sits behind an interface, local disk in S1 (A17); storage counts toward the Tenant Limit.
- **Tenant-owned:** Yes. **Retention-governed:** Yes (follows owning record). **[OR]**
- **Trace:** AST-19, PLT-38, PLT-41, PLT-49, AST-08; A17.

---

## 7. Cross-domain reference map

Arrows read "references". Counts are entities of the first domain that hold a reference into the second.

| From \ To | Platform | Identity | Audit | Config | Locations/Assets | Import/Files |
|---|---|---|---|---|---|---|
| Platform and Tenancy | P1-P3 internal; P9 to P10 | P4 to I3, I5; P7 to P4; P9 to I21 | P6 to A8, A9; P13 to A9 | P10 to C9; P9 to C12 | P2 is the root of L2 | P9 to F4 (logo) |
| Identity and Access | I-entities to P1 (Organization); I12 to P2 | internal | I1..I22 events produce A1 | I9 uses I10; I8 uses P9 policy | I14/L14: I9 restricts L9; I12 limits sites | I15 to F4 (evidence) |
| Audit and Records | A-entities to P1 | A6 scopes users | internal | A4 supplied by C10 | A5/A6 reach L9, L2, L17, L21 | A9 produces F4 |
| Configuration and Rules | C13/C14 to I1, I9, I13 | | C6 to A1 | internal; C10 to C9 | C3/C4 to L4/L9; C1/C2 feed L9, L11, L21 | |
| Locations and Assets | L2 to P2 (Site profile) | L9/L11/L12 actors are I1 | L-entities are retention-stamped (A5) | L11 reasons from C1; L9 fields from C3; L5 to C3 | internal | L18 to F4; L23 to F2 |
| Import and Files | F2 to P1 | F2 actor I1 | F2 to A1 | F1 versions | F2/F3 create L2, L4, L9, L21, L23 | internal |

**Coupling observations**
1. Audit and Records is referenced by everything and references nothing in return except by entity type and identifier; it is a pure sink (A7).
2. Identity depends on Platform (Organization, Site, Tenant Configuration) and on Configuration for password and session policy only.
3. Locations and Assets depends on Configuration (lists, custom fields), Import and Files (documents, import), and Identity (actors, roles); no other domain depends on it in S1, but every later slice (requests, work orders, PM, parts) will reference Asset and Location Node, so those two are the stable core.
4. Configuration and Rules depends on Platform (Organization, Pack Switch) and Audit (C6), and supplies Audit and Records with default Retention Policies (C10 to A4).
5. Cycle check: no domain-level cycle other than the expected Identity and Audit mutual reference (events about identity entities are audit events; audit events name an actor from identity), which is by type and identifier only and is not a structural dependency.

---

## 8. Derived, not stored

| # | Derived item | Computed from | Why not stored |
|---|---|---|---|
| D1 | Asset Timeline (AST-25) | L11, L12, L3, L23 (collapsed to daily aggregates), L17/L18, L19, F2 creation, tag/class/criticality changes in A1; later slices register further sources | A query, not an entity; each module owns its data and registers a read source returning event type, occurred at, recorded at, actor, summary, drill-through reference, location at the time, filtered by the viewer's Site Scope (Anil section 7, amendment) |
| D2 | Cost of Ownership (AST-23) | L9 purchase and replacement values, L24, plus labor, parts and other costs from work orders (S2+) | Computed on demand; in S1 only the asset-side values exist, the work-order side is a registered hook |
| D3 | Downtime interval and downtime hours | pairs of L11 out-of-service and return-to-service events | Never typed twice (Anil section 5) |
| D4 | Hierarchy roll-ups and ancestor/descendant lists (AST-03) | L2 parent links, L9 parent links | Ancestor-descendant rows are a physical aid maintained with each change, not a business object; roll-ups state whether they use the current tree or the tree as at an event |
| D5 | Current meter value and total meter life | L23 and L22 | Latest observed reading; sum across epochs |
| D6 | Qualification status (valid, expiring, expired) | I15 expiry | Computed from the date |
| D7 | Retention eligibility ("eligible, kept") | A5 and A6 | State of A5, recomputed by the nightly job; no purge without A7 |
| D8 | Tenant usage and storage consumption (PLT-43, PLT-49) | counts of users, sites, files per Organization | Operator-visible figures, never tenant content |
| D9 | Warranty status | L19 dates | Computed from dates |
| D10 | A user's effective permissions at a date | I11, I9, I10, I12 | Answers "was he allowed then?" |
| D11 | Chain health of the audit trail | A2 | Result of verification, quoted on export |
| D12 | Reports and KPIs, data-quality dashboard | read-only views (A15, DG3) | S5; S1 supplies only L25 hooks |
| D13 | Current location of an asset's history ("location at the time") | stamped on events | Stored on events at the time, not recomputed |

---

## 9. Technical constructs deliberately left to the Physical Data Model

These support the business objects above but are not business objects: idempotency-key store for API writes (A21); ancestor-descendant rows for the two trees (A23); staged raw import rows' storage form (A17, Anil section 6); tombstones for removed [OR] rows (A12); full-text search structures (A17); the audit table partitioning (A7); row-level security policies, the owner/application/operator database roles, and the session context (A3); generated label images; password and secret hashing detail (A10).

---

## 10. Out-of-scope entities considered and excluded

| Entity or concept | Decision | Reason | Hook left in S1 |
|---|---|---|---|
| Work Request, Work Order, task, labor, comments and mentions, closeout, signatures (WRQ, WOM) | Excluded: S2 | Slice S2 | Asset and Location Node references; timeline source contract; audit signature fields reserved; status event sign-off reference; Configuration Lists for work order types |
| PM schedule, PM set, checklist, inspection tracker (PMS, WOM-50) | Excluded: S3 | Slice S3 | Meter and thresholds exist; class has room for PM sets; retention trigger concept |
| Part, Stock, Purchase Order, Vendor, Supplier master (INV) | Excluded: S4 | Slice S4; BOM owner is INV-06 | BOM Line with a part placeholder; Supplier as free text on Asset |
| Reports, KPI definitions, dashboards, saved reports (RPT, DG1-DG7) | Excluded: S5 | Slice S5 | Data Quality Item; read-only reporting views reserved; derived list |
| Refrigerant appliance record (AST-13), Vehicle record (AST-14) | Excluded: pack content | Pack slices; Should items assigned outside S1 | Pack Flag Definition, Pack, custom fields; pack-owned attribute sets will attach to Asset |
| Check-in and check-out of portable assets (AST-30) | Excluded | Could, not in S1 | Asset status set can grow |
| Map view and monitoring (AST-27, AST-28) | Excluded | Could / later with sensors (DB5) | Site coordinates stored |
| Webhook, sandbox, ERP connector, email-to-request (PLT-30, 32, 33, 35) | Excluded | Not in the S1 item list | API keys and Service Accounts exist; webhook targets must block private ranges by default when built |
| Operator monitoring, usage metering (PLT-50, PLT-52) | Excluded | Hosted / Could, not in S1 | Tenant Limit, derived usage D8 |
| Support Grant use workflow (PLT-48) | Entity P7 kept as a hook; workflow excluded | PLT-48 is hosted and not in S1, but PLT-43 default-deny needs a defined exception | P7 |
| Sample data and demo mode (PLT-08) | Excluded | Could, handled by seed discipline, not by an entity | None |
| Licence key or licence enforcement | Excluded by decision | PLT-42, DH6 | None; Installation Profile has no licence field |
| Telemetry, usage analytics sent out | Excluded by decision | PLT-04, DH8 | None |
| Push device registration, offline sync queue entities | Excluded: 1b | P8, A12; web only in 1a | [OR] stamps on S1 entities |
| AI suggestions, AI feature settings (Module I) | Excluded | AI is defined last (P6) | Provenance fields reserved on Audit Event |
| Depreciation, accounting, fixed-asset ledger | Excluded | DC5, AST-18 text | Purchase and replacement values only |
| Separate "tenant" distinct from Organization | Excluded | Resolved: Organization is the tenant (0.2) | None |
| Generic soft-delete marker on entities | Excluded | A5 | Lifecycle states |
| Location-level or asset-level "document library shared across assets" | Excluded | Not required by AST-19; keep a Document attached to one owner | Copy by new revision |
| SAML 2.0 provider records | Designed behind I21; implementation deferred | No licence-clean library verified (amendment A10) | Protocol attribute |

### Items with no stored entity (explicit rulings so the trace has no gap)
- **X1 PLT-07 Security documentation pack:** a document set produced from the architecture, not data in the product.
- **X2 PLT-25 Dependency and vulnerability scanning:** a release process; its findings live in the build's reports, not in tenant data.
- **X3 PLT-40 Data dictionary and schema documentation:** this Logical Data Model and the Physical Data Model are the dictionary; generated at build, no entity.
- **X4 PLT-42 No licence enforcement:** a negative constraint; recorded as a deliberate absence (Installation Profile has no licence key, expiry or check).
- **X5 PLT-51 Hosted operations runbooks:** documents; the records of acting on them are Upgrade Record, Backup and Restore Record and Tenant Lifecycle Event.

---

## 11. Sensitive attributes (PLT-21)
Attributes classified secret are stored only in protected form, never shown after entry, never written to logs, exports, diagnostic bundles, audit old/new values (redacted) or web addresses. They are: I3 password verifier and previous verifiers; I2, I4 tokens; I5 secret; I7 code verifier; I18 key verifier; I19 token and PIN verifier; I21 client secret; P9 mail account secret. Files carry hashes, not contents, in audit. Encryption in transit and at rest is a Technical Architecture property over all entities.

---

## 12. Open notes for the Orchestrator session (nothing blocks Gate 1 here)
1. **P7 Support Grant** supports PLT-43 but PLT-48 itself is not among the 68 items; kept as a small hook entity. Strike if the Orchestrator prefers a strict 68-item boundary.
2. **Retention-governed additions** C16 (delivery log) and L16 (label issuance) follow Walter section 2 but exceed the amendment A8 list; defaulted to Yes pending a ruling (reversible).
3. **Quick-created assets** ("needs completion" flag) follow Rosalie section 7 and are not in the brief; the Orchestrator may strike L9's flag.
4. **Tag uniqueness** follows the amendment (unique within Organization among non-retired assets, after normalization). Rosalie's softer position (block within a Site, warn elsewhere) is not adopted.
5. **Personal-data erasure** on deactivated users is a counsel question and unresolved (A7 amendment; Walter and Priya disagree).
6. **PLT-53 MFA exemption** for operator/driver users is recorded as a decided, reversible exception (amendment), still flagged by Priya and Rosalie.
7. **AST-23 and AST-25** can only be satisfied in full when S2 and later slices register their sources; S1 delivers the asset-side data and the registration contract.
8. **AST-19 and AST-24 "offline"** parts belong to 1b / the Should-follow read-only cache (A12); only the data hooks (Document offline-wanted, [OR] stamps) are in S1.

---

## 13. Trace matrix: S1 items to entities

Count read from Runs\Run1\scope.md section 2: **68 items = AST 25 + PLT 43** (42 Must + 26 Should). An item maps to one or more entities, to a derived item (section 8), or, for five items, to an explicit no-entity ruling (section 10, X1 to X5).

### 13.1 Asset module (25)
| Item | Entities / derived |
|---|---|
| AST-01 | P2, L1, L2, L3 |
| AST-02 | L9, L2 |
| AST-03 | L9, L2, D4 |
| AST-04 | L9, L2, L13, L4 |
| AST-05 | L9, L13 |
| AST-06 | L4, L25, F3 |
| AST-07 | L9, L25 |
| AST-08 | F1, F2, F3, F4, L25, L2, L4, L9 |
| AST-09 | L4, L5, C3, C4 |
| AST-10 | L6, L7, L9, L4 |
| AST-11 | L9 |
| AST-12 | L8, L10, C9 |
| AST-15 | L11, L9, C1, C2 |
| AST-16 | L9, L11, A4, A5 |
| AST-17 | L12, L9, L2 |
| AST-18 | L9 |
| AST-19 | L17, L18, F4 |
| AST-20 | L20 |
| AST-21 | L19, L17, C11, C15 |
| AST-22 | L21, L22, L23, C1 |
| AST-23 | D2, L9, L24 |
| AST-24 | L16, L15, L9, C5 |
| AST-25 | D1, L11, L12, L3, L23, L18, L19 |
| AST-26 | L14, I11, I12 |
| AST-29 | L24 |

### 13.2 Platform module (43)
| Item | Entities / derived |
|---|---|
| PLT-01 | P11, P12 |
| PLT-02 | P12, P13 |
| PLT-03 | P13 |
| PLT-04 | P9, C17, I21 (constraint: only licensee-configured endpoints) |
| PLT-05 | P11, A9 |
| PLT-06 | C18, C17 |
| PLT-07 | X1 (no entity) |
| PLT-09 | P1 and the Organization attribute on every tenant-owned entity |
| PLT-10 | P1 (isolation rule 0.2; test fixtures are build artifacts) |
| PLT-11 | P1, P2, P3, I11, I12 |
| PLT-12 | P10, C9 |
| PLT-13 | I3, I4, I5, I6, I7, I8 |
| PLT-14 | I21, I22 |
| PLT-15 | I1, I2, A1 |
| PLT-16 | I9, I10, I11, I12 |
| PLT-17 | I16 |
| PLT-18 | I14, I15, I13 |
| PLT-19 | I8, I20, P9 |
| PLT-20 | I17, I18 |
| PLT-21 | Section 11 (sensitive attributes of I3, I18, I19, I21, P9) |
| PLT-22 | A1, A2 |
| PLT-23 | A3, A4, A5, A6, A7, A8 |
| PLT-24 | A9, A1 |
| PLT-25 | X2 (no entity) |
| PLT-26 | A1 |
| PLT-27 | C11, C12, C13, C14, C15, C16, C17 |
| PLT-28 | P9, C17, C16 |
| PLT-34 | L21, L23, F1, F2 |
| PLT-36 | C1, C2, C3, C4, C5, C6 |
| PLT-37 | C7, C8, C9, C10 |
| PLT-38 | P9, F4, L15 |
| PLT-39 | P3, P2 |
| PLT-40 | X3 (no entity) |
| PLT-41 | A9, F4, A1 |
| PLT-42 | X4 (no entity) |
| PLT-43 | P1, P4, P6, P7, D8 |
| PLT-44 | P5 |
| PLT-45 | P9, P10, C12, I21 |
| PLT-46 | P13, A9 |
| PLT-47 | P6, A6, A7, A8, A9 |
| PLT-49 | P8, C18 |
| PLT-51 | X5 (no entity) |
| PLT-53 | I19, I9, I8, I1 |

### 13.3 Reconciliation
- Items in scope: 68 (AST 25 rows in 13.1, PLT 43 rows in 13.2).
- Items mapped to at least one entity or derived item: 63.
- Items mapped to an explicit no-entity ruling (X1 to X5): 5 (PLT-07, PLT-25, PLT-40, PLT-42, PLT-51).
- **Unmapped: 0** (every one of the 68 has an entity, a derived item or a recorded no-entity ruling).
- Reverse check: every one of the 91 entities carries a Trace line naming at least one S1 item, or is marked Infrastructure with the PLT item that justifies it (P4, P7, P11, P12, P13 are Infrastructure; P7 cites PLT-43 for S1).
