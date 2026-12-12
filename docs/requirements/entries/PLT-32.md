---
id: PLT-32
title: "Sandbox (operator-created organization kind with synthetic data, banner, suppressed notifications)"
module: "Platform (PLT) - Sandbox and test mode"
priority: Should
phase: run6
slice: S5
status: Closed
resolved: 2026-11-09
resolution: "Run 6 R4, commits 6baaf00 (backend) and the R4b commit (K323-K334): built and verified red then green (R4 integration, structural, vitest, E2E run6-r4 4/4 with 0 failed requests on 16 page checks; affected chains run6-r1/r2/r3 and Run 5 green). Partial items as written in the change set section 6 and the register (no PDF; webhook push disabled by design (RS6); BI views installed mode only and organization-wide (RS8); sandbox created by the operator only (RS7); people not imported (invitations manual)). Disposition: resolved, integration and E2E verified; owed manual check: the webhook create in a real browser (K334)."
source: "Business_Requirements/cmms-business-requirements-H-platform.md:76 (PLT-32); Runs/Run6/work/grounding_B.md section 3 PLT-32, section 6 item 9; grounding_A.md 2.7, 4.4; Addendum Run 6 D19, D21, D22, D25, RS7"
parent: "PLT-32 (Module H). Round R4. The row text is one line; the design is the addendum's (D19). In-product self-service creation is NOT built (conservative, RS7)."
decisions: ["D19", "D16", "D17", "D21", "D22", "RS1", "RS7"]
owner-overlap: "PLT-44 (provisioning templates), PLT-43 (operator boundary), PLT-20 (keys), PLT-29 and PLT-30 (API and webhooks in a sandbox), PLT-27 and PLT-28 (notifications and mail, suppressed), RPT-03/17/23 (watermarked exports), PLT-41 and PLT-46 (tenant export and restore stay production-only)"
screens: ["scr-sbx-operator"]
components: ["TenantRegistryService.ProvisionAsync (extended)", "platform.organization.org_kind", "SandboxSeed (Worker, tenant scope)", "OutboxDelivery (suppression)", "ApiKeyMiddleware (kind check)", "SandboxBanner (frontend shell)", "sandbox watermark on exports", "ReportingEvents"]
---

# PLT-32 - Sandbox

## Requirement

Source text (Module H, controlling): "A **sandbox or test mode** for integration testing." (CMP 1/4, Fiix). Nothing else is stated (grounding_B: "undefined"). The design below is the addendum's D19 and the conservative defaults of grounding_B.

A sandbox is an ORGANIZATION of kind `sandbox`, created by the platform OPERATOR from a provisioning template flagged sandbox, with synthetic seed data, a permanent banner in every screen, outbound notifications suppressed, exports watermarked "SANDBOX", API keys that cannot cross the production boundary, and a reset by the operator. No real tenant data is ever copied in (no copy of a tenant, no tenant import into a sandbox). A tenant administrator can NOT create a sandbox in the product (RS7, conservative); a licensee asks the operator.

Screen: scr-sbx-operator (operator console: list of sandbox organizations with code, name, state, created, last reset; Create sandbox; Reset; all inside the operator realm `ww-operator`, `Api/Infrastructure/OperatorAuth.cs:12-29`, routes under `/api/v1/operator/...`; lazy operator feature route, NOT the `reports` parent). The tenant side has no screen except the permanent banner in the shell. Operator console rules apply: the operator never reads tenant data (`OperatorBoundaryTests.cs:11-17`: no operator service, endpoint or auth file may name `AppDbContext`), so seeding and reset run as Worker jobs in the new organization's own tenant scope.

REUSE (confirmed paths): operator provisioning `Api/Endpoints/OperatorEndpoints.cs:66` and `Modules.Platform/TenantRegistryService.cs:153` (`ProvisionAsync`: validates name, code, time zone, first admin email, template; refuses a name or code used anywhere in the installation), provisioning templates (`Modules.Platform/TemplateService.cs`, PLT-44: versioned, content validated against known keys, "a template never names or copies another organization's data"), tenant provisioning (`Modules.Tenancy/TenantProvisioning.cs`, `Hosting/PlatformRegistration.cs:48`), organization offboarding (status `offboarding` and `offboarded`, M002), dev seed through product services (`Wrenchwell.Tools/DevSeed.*.cs`, the precedent for a synthetic data set), outbox (`app.outbox_message`, M007), `OutboxDelivery` (`Modules.Notifications/OutboxDelivery.cs`), key prefix constant `ApiKeyHeader.Prefix = "wwk_"` (`Modules.Identity.Contracts/AccessManagementContracts.cs:39`). NET-NEW: `platform.organization.org_kind` (CHECK `production` | `sandbox`, default `production`; M069; column added to the `ww_app` column grant as at `M002_PlatformRegistry.generated.sql:433`), the sandbox template flag, `SandboxSeed`, outbox status `suppressed` (M069 widens the CHECK at `M007:78`, which allows pending, sending, sent, retrying, dead), key prefix kind, export watermark, banner, `reporting.sandbox.created/reset`. Grounded by search: sandbox, demo mode, is_demo, trial, org kind: no product hits (only CSP `sandbox` headers and DevSeed text).

### Rules

1. **Creation (operator only).** The operator picks a sandbox template (a template carries `kind: sandbox`; a production provisioning refuses a sandbox template and a sandbox provisioning refuses a production template), a name and a code with the suffix rule `<code>` 3 to 40 characters as today, a time zone and a first administrator email (a synthetic address pattern is suggested, a real person may be invited). The count of sandboxes per installation is limited by rule data (default 5, orchestrator default, to confirm).
2. **Synthetic data.** `SandboxSeed` runs once as a Worker job in the new organization's scope through product services and writes a fixed synthetic set (two sites, locations, asset classes, about 40 assets, parts and stock, vendors, PM schedules, a few work orders and requests, users with baseline roles). It reads nothing from any other organization. Imports of a tenant export or restore into a sandbox, and export of a sandbox into production, are refused (`Tools/TenantImport` and restore check `org_kind`).
3. **Banner.** `GET /me` (or the session payload) carries `orgKind`; the shell shows a permanent, non-dismissable band "SANDBOX - test data only. Nothing here is real and nothing is sent." on every screen, in the print views and in the sign-in page of the organization. A structural test fails the build if the shell has a path that hides it.
4. **Notifications suppressed.** For a sandbox organization the notifier writes email outbox rows with status `suppressed` (never claimed by `OutboxDelivery`) and the contact mailer (`IContactMailer`, request contacts) sends nothing; in-app notifications still appear inside the sandbox. Webhook events (PLT-30) are written but never served outside the sandbox. Mail settings of a sandbox cannot be pointed at a real server by default (the org's mail setting stays empty).
5. **Exports watermarked.** Every export of a sandbox is marked: the file name starts `SANDBOX-`, HTML and print views and packet ZIPs carry a visible "SANDBOX" band and the manifest field `environment: SANDBOX`, JSON carries `"environment": "SANDBOX"`; the CSV cell content is NOT altered (keeps the exact import round trip, `CsvText.Restore`) and the response carries `X-Ww-Environment: sandbox`. (Design choice to confirm; the stricter alternative is an extra `environment` column.)
6. **API keys cannot cross.** Keys issued in a sandbox carry prefix `wwt_` (production keys keep `wwk_`); `ApiKeyMiddleware` rejects a key whose prefix kind differs from its organization's `org_kind` (401, audited as `security.api_key_refused` with reason `key_kind_mismatch`). A key is bound to its organization, so this is defence in depth, not the only control.
7. **Reset (operator only).** An append-only ledger, hash-chained audit and the no-DELETE grants make an in-place wipe unsafe, so RESET is a replacement: the operator confirms by typing the code; the old sandbox goes through the existing offboarding path (`offboarding` then `offboarded`) and a new sandbox is provisioned from the same template with a fresh seed; its keys, users, files and events are new. The reset is recorded in the platform log (operator action) and as `reporting.sandbox.reset` in the NEW organization's audit chain; creation records `reporting.sandbox.created` the same way. **Spec-accuracy note:** D19 says "reset by the operator"; the replacement design is an interpretation forced by append-only tables, the Developer verifies that offboarding can purge a sandbox and that the code can be reused (otherwise a numbered suffix is used); orchestrator to confirm.

### State table (sandbox organization)

| From | To | Who | Rule |
|---|---|---|---|
| (new) | Provisioning | operator | sandbox template, `org_kind = sandbox`, first administrator invited |
| Provisioning | Active | Worker | `SandboxSeed` completed; `reporting.sandbox.created` audited in the new org |
| Active | Suspended | operator | existing suspension |
| Active | Offboarding | operator (reset or retire) | existing offboarding path |
| Offboarding | Offboarded | existing job | synthetic data purged by the existing offboarding rules |
| Offboarded | (replacement Provisioning) | operator (reset) | a new sandbox from the same template; reset audited in the new org |

Retention: sandbox records follow the same retention rules; nothing about a sandbox is carried into a production organization. Cost, role and tenant rules are the production ones (a sandbox is an ordinary tenant for isolation: RLS, `org_id`, site scope).

## SME lens notes

AI persona lenses, not experts; no certification claim. Tags: [V] [SME] [INF] [U].

- Priya Nair [SME]: integrators need a place to break things; the controls are a visible banner, no outbound mail or events, and keys that cannot touch production [V grounding_B PLT-32, INF].
- Priya Nair [SME]: an operator-created sandbox keeps production tenant data out of it by construction; a "copy my tenant to test" feature is the leak to avoid [INF].
- Imani Broussard [SME]: synthetic data must be generated, not sampled, so no real personal or asset data can appear [INF].
- Walter Fontaine [SME]: a sandbox export must never be mistaken for a record; the watermark in the file name and the print view is the guard [INF].
- Roles, tenant, export: RS; the stricter option is taken (RS7). The sandbox definition is an orchestrator default, to confirm (grounding_B gap 9).

## Acceptance

### PLT-32-AC1: The operator creates a sandbox with synthetic data

- **Given** an operator signed in to the operator realm and a sandbox-flagged template
- **When** the operator creates sandbox "acme-sbx" with a time zone and a first administrator email
- **Then** the organization exists with `org_kind = sandbox`, the Worker seeds the synthetic set (two sites, about 40 assets, parts, vendors, PM schedules, orders), the state becomes Active, `reporting.sandbox.created` is audited in the new organization, and no row of any other organization was read

### PLT-32-AC2: Template kinds do not mix (negative)

- **Given** a production template and a sandbox template
- **When** the operator provisions a sandbox from the production template and a production tenant from the sandbox template
- **Then** both are refused with 422 and a message naming the template kind, and nothing is created

### PLT-32-AC3: A tenant user cannot create a sandbox (negative)

- **Given** a tenant administrator of a production organization and a user with every permission
- **When** each calls the operator sandbox endpoints or searches the product for a create-sandbox action
- **Then** the operator endpoints answer 401 or 403 (operator realm only), no tenant screen offers creation, and the structural test shows no tenant-realm route creates an organization

### PLT-32-AC4: Permanent banner

- **Given** a signed-in user of a sandbox organization
- **When** the user opens a list, a form, a print view and the sign-in page
- **Then** the SANDBOX band is present on each, it has no dismiss control, and the structural test fails when a seeded probe component removes it

### PLT-32-AC5: Outbound notifications suppressed

- **Given** a sandbox administrator who triggers an invitation email, a report schedule delivery (RPT-03) and a request-contact mail
- **When** the Worker runs the outbox and the contact mailer
- **Then** every email outbox row is `suppressed` and never claimed, nothing is handed to any mail transport, the in-app notifications are visible inside the sandbox, and a production organization's mail delivery is unchanged

### PLT-32-AC6: Exports are watermarked

- **Given** a sandbox user with export rights
- **When** the user exports a CSV, opens a print view and requests an audit packet
- **Then** the CSV file name starts `SANDBOX-` and the response has `X-Ww-Environment: sandbox` with the cells unchanged, the print view and the packet carry the SANDBOX band and `environment: SANDBOX` in the manifest, and a production export has none of these

### PLT-32-AC7: Keys cannot cross the production boundary (negative)

- **Given** a sandbox key `wwt_...`, a production key `wwk_...` and a forged key whose prefix kind does not match its organization
- **When** each is presented to `/api/v1/...`
- **Then** matching keys work inside their own organization only, the mismatched key is refused 401 with `security.api_key_refused` reason `key_kind_mismatch`, no data is returned, and a sandbox key never reads a production organization (404)

### PLT-32-AC8: Reset replaces the sandbox

- **Given** a sandbox with data, users and a key
- **When** the operator confirms reset by typing the code
- **Then** the old sandbox goes to Offboarding and then Offboarded, a new sandbox is provisioned from the same template with a fresh seed, the old key and users no longer work, `reporting.sandbox.reset` is audited in the new organization, the operator log records who and when, and a production organization is untouched

### PLT-32-AC9: No real tenant data in, no sandbox data out (negative)

- **Given** a production tenant export file and a sandbox export file
- **When** the tenant import tool is run against a sandbox with the production file, and a sandbox file against a production organization
- **Then** both are refused with a stable message naming the organization kinds and nothing is written

### PLT-32-AC10: Isolation and sibling regression

- **Given** a production organization A and sandbox S
- **When** users of each read the other's records, and the existing provisioning of a production tenant is run again
- **Then** each gets 404 for the other's records (the isolation class has NC1_ and NC2_ methods), a production provisioning without `org_kind` defaults to `production` and behaves as before, and the outbox of production organizations still delivers

## Out of scope here

Tenant self-service sandbox creation (RS7); copying a real tenant into a test organization; sandbox billing or limits beyond the count; webhook push (PLT-30); a "test mode" key inside a production organization (rejected: mixes data kinds).

## Open questions

- The sandbox limit per installation (default 5) and the watermark choice (file name and header versus an extra CSV column).
- Whether reset should keep the same organization code (lean: yes when offboarding allows reuse).

## Test notes

unit: template kind check, key prefix kind check. structural: operator files do not name `AppDbContext` (OperatorBoundaryTests extended to the sandbox files), banner cannot be hidden, `suppressed` status never claimed by `OutboxDelivery`, no outbound client, migration lock entry. integration: every AC above with a real sandbox and a production tenant in the fixture, outbox suppression, key kinds, replacement reset, tenant import refusal, cross-org negative controls. frontend unit: banner component. e2e: operator creates and resets a sandbox; tenant user sees the band at 320 px.
