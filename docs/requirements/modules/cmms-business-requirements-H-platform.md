# Wrenchwell: Business Requirements (Draft v0.1) - Module H: Platform

**Companion to** Modules A to E. Source tags: **CMP n/4** (vendor pages), **RES n** (research), **REG** (collected regulation), **STK** (LiftWell stack rules, read earlier, a lesson not code to lift), **SME:xx** (AI persona opinion, session 07), **HO** (the handoff v2 constraints), **INF** (inferred), **DEC** (decision register). All priorities are proposals. **Phase tags:** 1a = web app first (P8), 1b = native mobile, L = later.
**What shapes this module:** CascadingWave sells software as output and does not run a SaaS platform (HO). Wrenchwell is **installed and operated by the licensee**.

## H1. Delivery and operation (PLT)

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-01 | **Two deployment modes from one codebase** (updated 2026-10-30): (a) **installed and operated by the licensee**: packaged containerized services, configuration by file or environment, health checks and logs, documented for the licensee's IT team; (b) **hosted and operated by CascadingWave when a client asks**, on the same multi-tenant platform (see H8) | Must (1a for the packaging and the multi-tenant design; the hosted service itself starts after the product is built) | HO; DEC DH1; SME:PN | DH1, DH10 |
| PLT-02 | **Upgrade path with rollback** between versions: additive database migrations that never rewrite earlier ones, a pre-upgrade backup step, a tested downgrade or restore | Must (1a) | STK (migrations additive, never rewrite earlier); SME:PN | none |
| PLT-03 | **Backup and restore** with documented procedures and a restore test | Must (1a) | SME:PN | none |
| PLT-04 | **No calls to CascadingWave, or to any third party the licensee has not configured, in installed mode**: no telemetry, no licence check, no update ping. Calls the licensee sets up itself (its mail server, its push provider, its identity provider, its ERP) are expected. Optional, opt-in diagnostics only. (In hosted mode CascadingWave monitors its own servers; that is operator-side and never ships in the installed product) | Must (1a) | SME:PN; panel review 1 (clarified, because email and push are outbound by nature) | DH8 |
| PLT-05 | About screen shows product version, licensee name and build; a **diagnostic bundle** an admin can export with sensitive data removed | Should (1a) | SME:PN | DH6 |
| PLT-06 | Background job monitor: PM generation, notification delivery, sync, imports; failures alert an admin | Should (1a) | SME:PN | none |
| PLT-07 | A **security documentation pack**: data flows, ports, encryption, dependency list, supported environments | Should (1a) | CMP stated (vendor SOC 2 claims, not applicable to installed software); SME:PN | none |
| PLT-08 | **Sample data and demo mode** for sales and training, kept out of production | Could (1a) | INF; Podium 2 demo mode standard | none |

## H2. Tenancy and organization

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-09 | **Multi-tenant platform** (decided 2026-10-30): one installation serves several tenants (customers or business units), each with its own organizations, sites, users, configuration and data; a tenant key on every record and database-level isolation | Must (1a) | STK (tenant key with row-level isolation); DEC DH2; SME:PN | none |
| PLT-10 | **Isolation tests with a negative control** (cross-tenant read, write and export attempts that must fail) run on every build | Must (1a) | STK; SME:PN | none |
| PLT-11 | **Organization, then sites**; permissions, settings, calendars and time zones scoped by site; cross-site views for permitted roles | Must (1a) | CMP 4/4 (multi-site); SME:MD, PN | none |
| PLT-12 | **Pack switches** per organization or site: Safety, Food, Regulated records, Fleet, HVAC and refrigerant, Healthcare (D9, WOM-52). **Switching a pack off or changing it** never deletes or hides retained records: they stay readable, exportable and under their retention (D10). While **open permits**, open regulated clocks, **pending signatures** or **open holds** exist under the pack, the switch-off is blocked until each is closed or reassigned; the message lists them (PEN-52); and the change is logged with who and why. Switching a signing rule on or off never changes a record already signed (AM-09) | Must (1a) | DEC D9; SME:WF | none |

## H3. Identity and access

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-13 | **Local accounts with multi-factor authentication** (authenticator app or passkey); password policy with uniqueness and aging; failed-login lockout with alert. Password aging is available to every tenant; on by default only when the Regulated records pack is on; a periodic credential review may replace it if counsel agrees. A user record can carry an identity verification (method, verified by, date) that a pack can require before signing, and an administrator can name a security contact role that receives lockout, repeated-failure and unauthorized-use alerts (PEN-23). (Amended by AM-05, Run 9.) | Must (1a) | CMP stated; REG 21 CFR 11.300; SME:PN, WF | none |
| PLT-14 | **Single sign-on** with the customer's identity provider: OpenID Connect and SAML 2.0 | Should (1a) | CMP 4/4 (SSO, mostly higher tiers); Fiix states SAML 2.0 and OIDC [V]; SME:PN | DH3 |
| PLT-15 | Users are **deactivated, never deleted**; invitations, role changes and deactivation are logged | Must (1a) | REG 21 CFR 11.100(a); WOM-49; SME:WF | none |
| PLT-16 | **Roles and permissions**: baseline roles (WOM-41) and custom roles; permission per action (view, create, edit, approve, sign, close, export, administer) and per site | Must (1a) | CMP 4/4; SME:PN, WF | DH4 |
| PLT-17 | **Delegation**: an approver can name a delegate for a period, logged | Should (1a) | SME:PN, MD | none |
| PLT-18 | **Qualification record** on each person (D6) and teams or groups for assignment and permissions. **A record can carry a scope (a document and revision, a procedure and revision, an asset class), a role (authorized, affected, other), structured basis values, attestation ticks, an assessor, and an ended date (PEN-29). An asset class, work order template, checklist or permit template can name the qualification types it needs (PEN-30).** | Must (1a) | DEC D6; CMP 1/4 (Fiix certification tracking); AM-04 | none |
| PLT-19 | Session timeout configurable; optional **IP allow-list** by user or group | Should (1a) | CMP 1/4 (Fiix); SME:PN | none |
| PLT-20 | **Service accounts and API keys** with scoped permissions, expiry and revocation | Must (1a) | SME:PN | none |

## H4. Security, audit and retention

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-21 | Encryption in transit and at rest; secrets kept out of code, logs and URLs; no sensitive data in query strings | Must (1a) | STK (no sensitive data in URLs or logs); SME:PN | none |
| PLT-22 | **Append-only audit service** used by every module: who, when, what, old value, new value; the application's database role cannot change audit rows | Must (1a) | STK; REG 21 CFR 11.10(e); SME:WF, PN | none |
| PLT-23 | **Retention engine** (WOM-49): retention per record type, legal hold, no user delete inside retention, default after expiry is keep, retention anchors (PEN-16), a source floor with recorded acknowledgment (PEN-15), and audit rows that follow the longest record they cover (Amended by AM-11, Run 9.) | Must (1a) | DEC D10; REG (see WOM-49) | none |
| PLT-24 | **Export with audit data**: any record can be exported in readable and electronic form with its audit trail | Must (1a) | REG 21 CFR 11.10(b); SME:WF | none |
| PLT-25 | Dependency and vulnerability scanning each release; supported-version and end-of-life check when the stack is declared at onboarding | Must (1a) | Podium 2 onboarding rule; STK | none |
| PLT-26 | Failed-login, permission-denied and admin-change events are logged and reportable | Should (1a) | REG 21 CFR 11.300(d); SME:PN | none |

## H5. Notifications

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-27 | Notification service: in-app, email and push; English templates; user preferences and quiet hours (emergencies override); escalation rules; delivery log | Must (1a email and in-app; 1b push) | CMP 2/4 push; SME:PN, RT; WOM-33 | DH7 |
| PLT-28 | Email through the **licensee's own mail server or provider**; CascadingWave runs no mail or SMS service. No SMS in version one | Must (1a) | HO; DEC D8; SME:PN | DH7 |

## H6. Integrations

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-29 | **Documented, versioned REST API** for every major record; **no tier gating** | Must (1a) | CMP 4/4 (API; gated at three vendors); SME:PN | DH5 |
| PLT-30 | **Webhooks** for events (work order created, status changed, meter reading, stock low) | Should (1a) | CMP 2/4 (Zapier at UpKeep and MaintainX) | DH5 |
| PLT-31 | **CSV import and export** for assets, locations, parts, vendors, PMs, work orders and users, with validation | Must (1a) | CMP 4/4; RES 6, 8 | none |
| PLT-32 | A **sandbox or test mode** for integration testing | Should (1a) | CMP 1/4 (Fiix sandbox) | none |
| PLT-33 | **Connector framework** for ERP (purchase orders, receipts, stock) built on the API | Could (L) | CMP 4/4 stated | DH5 |
| PLT-34 | **Meter and sensor readings** arrive through the API and CSV (DB5) | Must (1a) | DEC DB5; SME:AR | none |
| PLT-35 | **Email-to-request** (inbound email creates a request) and **calendar feeds** of schedules | Could (L) | INF | none |

## H7. Administration and configuration

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-36 | Statuses, priorities, work order types, reasons, categories, custom fields, templates and numbering are **configuration, not code**, changed by an admin with a change log | Must (1a) | CMP 4/4; SME:PN, MD | none |
| PLT-37 | **Pack content as data**: inspection templates, deadline clocks, retention defaults and thresholds carry a version, a source citation and effective dates, and can be updated without a code release Pack content as data also covers record types with their fields, status list, regulated flag and signature level (PEN-13), signature meanings and ordered slots (PEN-20), retention floors with their source citation (PEN-15), required-item lists for audit packets (PEN-48) and qualification requirements (PEN-30); like the rest of pack content these carry a version, a source citation and effective dates. (Extended by AM-12, Run 9.) | Must (1a) | STK (no regulatory numbers in code); REG (rules change, for example 396.3 amended July 21, 2026) | none |
| PLT-38 | **Branding**: licensee logo and name on printed work orders, labels and reports; full white-label is a Could | Should (1a) | CMP 1/4 (Fiix branding; Limble white label at Enterprise) | DH9 |
| PLT-39 | Time zones and business calendars per site | Should (1a) | CMP 1/4 (Fiix) | none |
| PLT-40 | A **data dictionary** and database schema documentation | Should (1a) | CMP 1/4 (Fiix); SME:PN | none |
| PLT-41 | **Complete data export** in open formats with documented schema, including files and audit data; supports an exclusive-tier handoff | Must (1a) | SME:PN; HO (exclusive tier) | none |
| PLT-42 | Licence terms are contractual; **no licence enforcement** mechanism in version one | Must (1a) | SME:PN | DH6 |

## H8. Multi-tenant platform operations and optional hosting (added 2026-10-30)

**Why:** the Orchestrator ruled that the platform is multi-tenant and that CascadingWave may host for a client who asks. The licensee-operated install stays the default. These requirements are designed in from the start; the hosted service itself is operated after the product is built. Service terms and pricing are the Orchestrator's.

| ID | Requirement | Priority | Source | Open question |
|---|---|---|---|---|
| PLT-43 | **Operator console** for the platform operator, separate from tenant administrators: create, suspend, reactivate and offboard tenants; see health, usage and storage per tenant. The operator has **no access to tenant data by default** | Must (1a design; used when hosting starts) | SME:PN | DH10 |
| PLT-44 | **Tenant provisioning** from a template (default configuration, pack switches, first administrator invited), scripted and logged | Should | SME:PN | none |
| PLT-45 | **Per-tenant configuration**: branding, SSO settings, mail settings, notification templates, pack switches, retention defaults; custom domain or subdomain as a later item | Must (1a); custom domain Could | CMP 1/4 (Limble white label); SME:PN | none |
| PLT-46 | **Per-tenant backup, restore and export** (including files and audit data); restoring one tenant does not touch the others | Must | SME:PN; PLT-03, PLT-41 | none |
| PLT-47 | **Offboarding**: on end of service the tenant's export is delivered, then data is kept or purged by contract and retention rules (D10), with a purge record; nothing is purged inside a retention period or legal hold | Should | SME:PN, WF; DEC D10 | none |
| PLT-48 | **Support access**: operator staff can see tenant data only through a time-limited grant from the tenant, fully logged, with the log visible to the tenant | Must (hosted) | SME:PN, WF | none |
| PLT-49 | **Per-tenant limits and fairness**: rate limits, storage quotas and job-queue fairness so one tenant cannot degrade others | Should | SME:PN | none |
| PLT-50 | **Operator monitoring across tenants**: availability, job failures, sync backlog, error rates and security events, with alerts. Never present in installed mode | Must (hosted) | SME:PN | none |
| PLT-51 | **Hosted operations runbooks**: upgrade, incident, restore and offboarding procedures, and a security summary for customer reviews | Should | SME:PN | none |
| PLT-52 | **Optional usage metering** per tenant (users, sites, storage) for CascadingWave's own billing decisions; the product enforces no per-seat limits (P2) | Could | DEC P2 | none |
| PLT-53 | **Operator and driver role**: a limited role for people who do pre-use inspections, daily vehicle reports and requests but are not maintenance staff; sign-in by QR scan plus PIN on a shared or personal device; no per-seat limits (P2) | Must (1a) | Panel review 1; REG 1910.178(q)(7), 396.11(a); SME:TB, RT, PN; MOB-22 | DR2 |
| PLT-54 | **Onboarding package**: an import wizard with column mapping, dry run and error report; QR and barcode label printing; a starter class library the licensee fills; a guided checklist of first steps. A time-to-first-value target is set with practitioners (vendors state 2 to 6 weeks, UpKeep, and about 3 weeks per site, MaintainX) | Should (1a) | CMP stated (implementation claims); competitive review CR-06; DEC DS3; SME:PN, MD | Target to set in discovery |

## Decisions (working defaults from the SME personas; not yet ruled)

| # | Decision | Recommended |
|---|---|---|
| DH1 | Delivery model | **Ruled 2026-10-30:** installed and operated by the licensee by default; **CascadingWave hosts on request** (optional). Both modes from one codebase |
| DH2 | Tenancy | **Ruled 2026-10-30: multi-tenant platform**; isolation tests with a negative control |
| DH3 | SSO timing | Local accounts with MFA first; SSO (OIDC then SAML) as a Should in 1a |
| DH4 | Roles | Baseline plus custom roles from the start; permission per action and per site |
| DH5 | API and integrations in Phase 1 | REST API, webhooks, CSV in 1a; ERP connectors and email-to-request later |
| DH6 | Licence enforcement | None in version one; show licensee name and version |
| DH7 | Notification delivery | Licensee's mail server or provider; push provider chosen at architecture |
| DH8 | Telemetry | Off by default; opt-in diagnostics only |
| DH9 | Branding | Logo and name on documents; white-label as a Could |
| DH10 | Timing of the hosted service | Design multi-tenant operations in from the start (H8); operate the hosted service after the product is built |

## Counts
52 requirements (PLT-01 to 52). New SME created: Priya Nair (platform and security administrator).
