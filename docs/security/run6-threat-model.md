# Run 6 - Threat model: reporting, KPIs, exports, delivery, API, webhooks, BI views and sandboxes

**Date:** 2026-11-10 (round R4c docs, obligation O4). **Applies to:** the Run 6 build on branch
`feature/20261109-wrenchwell-run6` at the close of round R4b (`60bad65`). The Run 1 and Run 2 summary is
[threat-model.md](threat-model.md); Run 3 is [run3-threat-model.md](run3-threat-model.md), Run 4
[run4-threat-model.md](run4-threat-model.md) and Run 5 [run5-threat-model.md](run5-threat-model.md). Their controls
(row-level security, audit chain, retention guard, CSRF, sessions, site scope, cost omission) apply to every Run 6 table
and route.

Code: `backend/src/Wrenchwell.Modules.Reporting/` and `Wrenchwell.Modules.Reporting.Contracts/` (new in Run 6),
`Wrenchwell.SharedKernel/CsvStreamWriter.cs` and `CsvText.cs`, `Wrenchwell.Data/ExportPlan.cs`,
`Wrenchwell.Api/Infrastructure/ApiVersioning.cs`, `CsvStreamResult.cs` and `SandboxWatermark.cs`,
`Wrenchwell.Modules.Platform/SandboxService.cs`, `Wrenchwell.Hosting/KpiSnapshotJob.cs` and `ReportScheduleJob.cs`.
Migrations: M069 reporting core, M070 KPI sets (budgets), M071 reports, dashboards and alerts, M072 delivery and platform
(schedules, deliveries, webhooks, onboarding, BI access), M073 carry-over constraints
(`backend/src/Wrenchwell.Data/Migrations/Sql/`). Tests named below are in `backend/tests/Wrenchwell.Tests.Integration/Run6/`,
`Wrenchwell.Tests.Structural/Run6Round*.cs` and `Wrenchwell.Tests.Unit/Run6/` unless a path is given.

STRIDE: **S**poofing, **T**ampering, **R**epudiation, **I**nformation disclosure, **D**enial of service, **E**levation
of privilege. Fork numbers (K272 to K334) point to `docs/requirements/run6-decision-register.md`; D, A and RS numbers to
`docs/architecture/Wrenchwell_Run6_Architecture_Addendum_v1.md`. "RS" marks a ruling for Owner: the conservative option was
built. These are AI-persona leans, not an expert or compliance sign-off; nothing here is a legal, audit or accounting
opinion. Compliance reports are record-keeping aids and make no compliance claim.

## 1. Report access and cost disclosure (RPT-05, RPT-06, D2, D3, A11, RS1)

One gate, `ReportAccess`, is used by the KPI library and trend, catalog reports, the builder, saved reports, dashboards,
exports, schedules, the executive summary, packets and the API reads.

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| E | `reports.*` alone opens tenant data | The `reports` area is necessary, never sufficient: each dataset, KPI and compliance report declares its source area and verb, and rows come only from sites where the caller holds every source verb (`SitesAsync`). Without it: 403 `report_source_forbidden`. No new verb was added (no CHECK widening); no plan, tier or pack flag hides a report (RPT-06) | `R1ReportAccessTests.RPT05_AC2_*`, `RPT05_AC10_*`; `Run6RoundR1ReportingTests.RPT05_AC1_GivenRun6Migrations_WhenRead_ThenNoPermissionCheckWidening`, `RPT06_AC6_*`, `RPT05_GivenApiHost_WhenReportsRoutesEnumerated_ThenEveryRouteGatedByTheReportsArea`; `Run6RoundR2Tests.Contract4_*`, `Run6RoundR3Tests.RPT01_GivenCatalogDefinitions_WhenReflected_ThenEachDeclaresSourceAndExportVerb` |
| E | A dashboard-only person reads the catalog (A11) | `reports.view` alone opens dashboards and Home only. The KPI library, catalog, viewer, builder and saved-report runs need `reports.view` plus one of create, export, approve or administer (K315, K320: a baseline Technician gets 403 on a shared saved report). Dashboard tiles skip the A11 rule but keep the source verb and cost rule per tile (K317). The menu and screens read the server's decision (`GET /api/v1/reports/access`); the client never re-derives it | `R1ReportAccessTests.RPT05_A11_*`; `R3bServerTests.K320_GivenThreeCallers_WhenAccessRead_ThenFlagsMatch`; `R3DashboardTests.RPT22_AC2_*` |
| I | A site the caller may not see is guessed | Site filters and record ids outside the caller's view answer 404 with no body detail; another organization's ids answer 404 | `R1ReportAccessTests.RPT05_AC3_*`, `RPT05_AC8_*`; `R3CatalogTests.RPT01_AC2_*`, `RPT23_AC8_*`; `R3OpsLeaderTests.RPT20_AC8_*` |
| I | Cost reaches a person without `work_orders.view_costs` | Cost columns are OMITTED (absent, never zero or null) unless the caller holds `view_costs` at EVERY site in scope: a mixed-site caller loses cost for the whole result (Gate 3 Q3); a single-site read uses the right at that site. Cost KPI tiles show "Not available for your role" (reason `restricted`). Cost KPI targets (K290), cost parameters such as the downtime rate (K294) and budgets (K304: `reports.administer` plus `view_costs`) are absent too. Purchasing prices need `purchasing.order` or `purchasing.approve` at every site in scope (K250) | `R1ReportAccessTests.RPT05_AC4_GivenMixedSiteCostCaller_WhenCostKpiTrendRead_ThenValueAbsentForWholeResult`, `RPT05_AC5_*`; `R3CatalogTests.RPT01_AC3_*`, `RPT01_AC4_*`, `RPT23_GivenViewCostsAtOneSiteOnly_WhenStockRunAcrossSites_ThenCostColumnsAbsent`; `R2CostKpiTests.RPT11_AC8_*`; `R2BudgetTests.RPT27_AC1_GivenAdministerWithoutCostRight_WhenSetOrRead_ThenRefused`; `R1TargetTests.RPT14_Contract6_*`; `R3OpsLeaderTests.RPT20_AC3_*` |
| I | An API key reads cost | API keys never hold `view_costs` (MachineActions rule). Keys may hold `reports.view` and `reports.export` only; a request for a cost scope is refused; cost KPIs are listed `available: false` for keys | `R1ReportAccessTests.RPT05_AC6_*`; `R2CostKpiTests.RPT11_AC8_GivenServiceAccountKey_WhenCostKpisLive_ThenRestricted`; `R4ApiTests.PLT29_AC5_GivenViewCostsScope_WhenRequested_ThenRefusedAndHumanOnlyAreas403`, `RPT24_AC2_*` |
| E | Sharing widens access | A share names roles or sites; the viewer always runs with the viewer's own access (never the owner's); a shared tile the viewer cannot read shows a notice, never a figure. Share cap rule `reporting.share.max_shares_per_object` (20) | `R3SavedReportTests.RPT02_AC5_*`; `R3DashboardTests.RPT22_AC2_*` |
| T | The builder becomes a query channel | The builder composes over allow-listed datasets and columns only; the spec is JSON, never SQL text; one `ReportQueryBuilder` produces parameterised queries; unknown column or operator 422, cost column without the verb 422, out-of-site filter 404; row cap and statement timeout from rule data `reporting.query` (2000 rows, 15 s) | `R3BuilderTests.RPT02_AC2_GivenSqlTextOrInjectedColumn_WhenPosted_ThenRefused`, `RPT02_AC3_*`, `RPT02_AC4_*`, `RPT02_AC5_*`, `RPT02_AC6_*`; `Run6RoundR3Tests.Contract3_*` |
| T | A KPI is computed differently from the definition it displays (Tier 1 class) | The displayed formula text is built from the saved parameters by the same code that computes; versions are append-only with immutable parameters; a different person approves (`reports.approve`, 409 `kpi_self_approval`; RS2); a new version never rewrites a stored snapshot; `pm.compliance` counts exactly as the PM KPI definition it shows (K307) | `R1KpiLibraryTests.RPT08_O7_*`, `RPT08_AC3_*`, `RPT08_AC5_*`; `R1SnapshotTests.RPT07_AC5_*`; `R2WorkKpiTests.K307_*`; `Run6RoundR4Tests.RPT21_AC7_GivenExecSummaryBuilder_WhenScanned_ThenNoSecondDerivation` |
| E | A hosted operator reads tenant reporting data | Reporting lives inside the tenant scope only; `OperatorBoundaryTests` name the Reporting module (with a failing control); operator realm calls to `/reports` are refused | `R1ReportAccessTests.RPT05_AC7_*`; `Run6RoundR1ReportingTests.RPT05_AC7_*`; `Run6RoundR4Tests.RPT21_AC8_*` |

## 2. Exports and audit packets (RPT-23, PLT-31, RPT-17, CO-R6-6, D13, RS5)

Every CSV export now runs the one `ExportPlan` and streams through `CsvStreamWriter` (K313, K314, K319).

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| E | Export without the right | A report export needs `reports.export` PLUS the source area's export verb (or view where the area has no export verb) at the site; missing either is 403 and writes no event | `R3CatalogTests.RPT23_AC2_GivenMissingEitherVerb_WhenExported_Then403AndNoEvent`; `R3SavedReportTests.RPT23_*` |
| I | An export names another organization's or an unknown site | 404 on EVERY export before the count query (K314 as amended by K319). A same-organization site outside the caller's view keeps each export's existing rule (work orders and requests 200 with no rows; purchasing, requisitions, calibration 404) | `R3ExportStreamingTests.K314_*`, `CO_R6_6_AC8_*` |
| D | A large export exhausts memory | Order: site check, count-only query, cap check BEFORE the first byte (422 `export_too_large` with row count and maximum; nothing written, no event), audit event committed, then rows pulled lazily and written in a chunked response. Caps: `reporting.export.max_rows` 50 000 (queue rows 10 000), `exports.max_rows` 50 000 for work orders, requests, negative overrides, scheduling and automation, and the existing inventory and purchasing caps (K313; orchestrator defaults to confirm). The silent 5000 and 10000 cuts are gone. A mid-stream server error aborts the connection (never a complete-looking short file) and logs the organization id and error type only | `R3CatalogTests.RPT23_AC4_GivenCapOne_WhenTwoRowReportExported_Then422BeforeFirstByte`; `R3ExportStreamingTests.CO_R6_6_AC2_*`, `CO_R6_6_AC3_*`, `CO_R6_6_AC9_*`; `CsvStreamWriterTests.CO_R6_6_AC1_GivenTwoThousandRows_WhenStreamed_ThenFirstBytesBeforeLastRowPulled`, `CO_R6_6_AC5_*`; `Run6RoundR3Tests.CO_R6_6_GivenExportSources_WhenScanned_ThenNoWholeFileCsvTextWrite`, `CO_R6_6_GivenEndpoints_WhenScanned_ThenNoBufferedCsvRoute` |
| R | An export is not traceable | One audit event per export (`reporting.export.created` or the module's own `*.export.created`): report, filter, row count, site scope and the cost flag, never rows. It is committed before streaming (commit-then-read), so it exists even when the client walks away | `R3CatalogTests.RPT23_AC1_*`; `R3ExportStreamingTests.CO_R6_6_AC4_*` |
| T | Spreadsheet formula injection | `CsvText.Neutralise` widened (CSE-R5-48): a value starting with tab, CR or LF, or with = + - @ or their full-width forms after any leading whitespace, gets one leading quote; header cells too; numbers are never neutralised; `Restore(Neutralise(v)) == v` exactly (K311 amended the pinned `" =x"` case on purpose) | `CsvNeutraliseWideningTests.CO_R6_6_AC6_*`, `CO_R6_6_AC7_*`, `RPT23_AC5_*`; `Wrenchwell.Tests.Unit/Run3/CsvNeutraliseTests` |
| I | A print view leaks past the cap or the audit | Print mode (`run?print=true`) is capped by `reporting.print.max_rows` (1000), carries a truncation notice and writes no export event (it is a screen) | `R3bServerTests.K320_GivenPrintCapTwo_WhenPrintRun_ThenTwoRowsTruncatedNoticeAndNoExportEvent` |
| I | An audit packet reaches the wrong person | A record packet (work order, asset or PM schedule; K330) needs `records.export` at ALL sites plus `reports.export`; it is a queued job keyed by `X-Client-Operation-Id`; the ZIP (HTML view, CSV/JSON, attachments; no PDF) is served to the requester only (404 for anyone else, 409 not ready, 410 expired); no cost without `view_costs` | `R4PacketTests.RPT17_AC4_*`, `RPT17_AC5_AC6_*`, `RPT17_AC7_*`, `RPT17_AC8_*`; `R4bServerTests.K329_GivenPacketRequested_WhenListed_ThenOnlyTheRequestersPackets`, `K330_*` |

## 3. Scheduled delivery and the executive summary send (RPT-03, RPT-21, D12, D26, RS3)

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| E | The job's system actor delivers the owner's (or everyone's) view | System jobs bypass per-user access, so each recipient is evaluated explicitly as that user (`ReportAccess.ActAsRecipient`, `IAccessEvaluator.ForUserAsync`) before any content is built: the content is that recipient's sites and cost right only. A scheduled CSV checks the same rule as an interactive export for that recipient (K327) | `R4ScheduleTests.RPT03_AC2_AC3_*`, `RPT03_K327_*`; `R4ExecSummaryTests.RPT21_AC3_*` |
| E | Delivery to someone who has lost access | Recipients are checked at save and at run. Inactive: `skipped_inactive` / `recipient_inactive`; lost `reports.view` or `reports.export`: `skipped_no_access` / `access_lost` (both removed from the list, owner told once); no source verb: `skipped_no_access` / `no_source_access` (kept) | `R4ScheduleTests.RPT03_AC4_GivenLostAccessAndDeactivated_WhenJobRuns_ThenSkippedAndLoggedOthersDelivered` |
| I | Rows leave the organization | Recipients are users of the organization only (422 `recipient_invalid` otherwise). The email is ENQUEUED through `INotifier` to the organization's own mail server and carries a link, never rows and never an attachment; the link needs sign-in and the recipient's access at opening (404 otherwise). The stored CSV is readable by that recipient only | `R4ScheduleTests.RPT03_AC1_GivenInvalidRecipients_WhenSaving_ThenRefused`; `R4bServerTests.K329_GivenSend_*`; `R4ExecSummaryTests.RPT21_AC2_AC6_*` |
| T | A retried or raced run delivers twice | A claim row per schedule and period (`uq_report_schedule_run_period`) is inserted and committed first; each recipient runs in its own unit of work; a recipient who already has a delivery row is left alone; a stale claim (15 min) or a failed first attempt is taken over once (attempt 2 at most) | `R4ScheduleTests.RPT03_AC5_GivenCompletedRun_WhenRetriedAndRaced_ThenNothingDeliveredTwice`; `R4bServerTests.K332_*` |
| I | The delivery log becomes a copy of the data | `report_delivery` stores who, when, method (`in_app`, `email_enqueued`, `csv_file`), status, reason, row count, content hash and the cost flag, never the rows | `R4ScheduleTests.RPT03_GivenDeliveredRun_WhenLogRead_ThenNoRowContent` |
| D | A cap breach produces a partial file | Above the cap the recipient's row is `failed` / `export_too_large`; no truncated file is sent | `ReportScheduleService.DeliverAsync` (code) |

Runbook: [report-schedule-failures.md](../runbooks/report-schedule-failures.md).

## 4. Platform API: versioning, OpenAPI and keys (PLT-29, RPT-24 part A, D16)

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| T | A breaking change reaches v1 clients silently | Written policy [../api/versioning.md](../api/versioning.md): additive only within v1; `X-Api-Version: v1` on every answer; `/api/v2` and any other version answer 404 `version_not_available` with `X-Api-Supported-Versions: v1`; deprecation by endpoint metadata with at least 180 days notice (the host refuses to start otherwise), 410 `endpoint_sunset` after. The one integrity exception is logged in the changelog (requisition approve) | `R4ApiTests.PLT29_*`; `Run6RoundR4Tests.PLT29_GivenPolicyDocs_WhenRead_ThenWrittenAndIntegrityEntry`, `PLT29_AC2_GivenDeprecationMetadata_WhenRead_ThenAtLeast180DaysNotice` |
| I | The OpenAPI document discloses more than metadata | `GET /api/v1/openapi.json` needs a session or an API key; it holds route and permission metadata only (no tenant data, no secret); operator routes are not documented. The committed copy is checked by `--openapi-check` | `R4ApiTests.PLT29_AC3_*`, `PLT29_AC5_GivenOpenApiDocument_WhenIssueRouteRead_ThenAnyOfPermissionListed`; `Run6RoundR4Tests.PLT29_AC3_*` |
| S | A key is leaked through a URL | A key in the query string is refused; keys go in `X-Api-Key` only | `R4ApiTests.RPT24_AC1_GivenKeyInQuery_WhenCalled_ThenRefused` |
| E | A key reaches human-only areas or cost | Users, roles, service accounts, webhooks management, configuration and settings are human-only (403); scopes stay view, create, edit, export; `view_costs` is never grantable; report rows and CSV for keys apply the same `ReportAccess` gate and are audited | `R4ApiTests.PLT29_AC5_GivenViewCostsScope_*`, `RPT24_AC1_AC2_*`, `RPT24_AC3_AC4_*` |
| E | Sandbox keys work in production or the reverse | Production keys start `wwk_`, sandbox keys `wws_`; a key of the other kind is refused 401 and audited (`security.api_key_refused`, reason `key_kind_mismatch`) | `R4SandboxTests.PLT32_AC7_*` |

## 5. Webhooks and the signed pull feed (PLT-30, D17, A9, C-09, RS6)

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| E | A single right creates a data feed | Creating a subscription needs `reports.administer` at the route AND `service_accounts.administer` in the service (C-09); management is person-only (keys 403 `person_only`); the subscribing service account must be active and hold `reports.view` and the source verb of every chosen event type | `R4WebhookTests.PLT30_C09_*`, `PLT30_AC1_GivenAccountWithoutSourceVerb_*`, `PLT30_GivenKey_WhenAdministeringWebhooks_Then403` |
| I | The secret is stored or logged in clear | The secret (`whsec_` + base32 of 32 random bytes) is shown once in the create and rotate answers (`Cache-Control: no-store`), stored only as Data Protection ciphertext (HMAC needs it, so it cannot be hashed), never logged or audited; revoke destroys it | `R4WebhookTests.PLT30_AC1_GivenAdministrator_WhenSubscribing_ThenSecretShownOnceNeverStoredOrAudited` |
| S, T | A forged or replayed event | Payloads are canonical JSON; `v1` is the hex HMAC-SHA256 over `t.payloadSha256.seq`, signed again at serve time with a fresh `t`; replay window rule `webhooks.replay_window_seconds` (300) for the consumer to check | `R4WebhookTests.PLT30_AC2_*` |
| I | Events cross sites, subscriptions or organizations | The feed (`GET /api/v1/events?after=`, `POST /api/v1/events/ack`) is machine-only and serves only the caller's own subscription; each event's source permission is re-checked at serve time (withheld otherwise); a site-limited subscription receives only its sites (PM-overdue events carry no site and are not sent to site-limited subscriptions); events are thin (ids, numbers, status, times; no cost, names or free text) | `R4WebhookTests.PLT30_AC4_*`, `PLT30_AC5_*`, `PLT30_AC3_*` |
| R | The event trail is altered | `webhook_event` and `webhook_delivery_log` are append-only (SELECT and INSERT only); each serve is logged `served` by sequence without the payload; a paused subscription serves nothing new; a revoked one answers 409 | `R4WebhookTests.PLT30_AC6_*` |
| I | The product makes an outbound call (SSRF, egress) | No outbound HTTP client exists. The target URL is optional, https only, literal private, loopback and link-local hosts and localhost refused, stored for the consumer's own tooling and never called. The push seam has one implementation, `DisabledWebhookPushDispatcher`; `webhooks.push_enabled` is false. Design: [webhook-push-design.md](webhook-push-design.md) | `Run6RoundR4Tests.PLT30_AC7_GivenPushSeam_WhenReflected_ThenOnlyTheDisabledDispatcher`, `PLT30_AC7_GivenReportingSource_WhenScanned_ThenNoOutboundClient`; `NoEgressAndNoLicenceTests` |

## 6. BI read-only views (RPT-24 part B, D27 revised by A1, RS8)

Installed mode only. Runbook: [bi-readonly.md](../runbooks/bi-readonly.md).

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| E | A BI login reads another organization | `ww_reporting` is NOLOGIN, not superuser, not BYPASSRLS (M072 refuses otherwise). Policies `ww_bi_read ... FOR SELECT TO ww_reporting` key every base table to `reporting.current_bi_org()`, which looks up the organization registered for `current_user` in `reporting.bi_login` (by role oid) through a SECURITY DEFINER function; an unregistered login reads nothing (fail closed) | `R4ApiTests.RPT24_A1_*`, `RPT24_AC7_NC1_GivenRegisteredLogins_WhenSelecting_ThenOwnOrganizationOnlyAndSetDoesNotWiden` |
| E | `SET app.org_id` widens access | No session setting is involved: the registry is keyed by role oid, not by a custom setting; a session `SET app.org_id` changes nothing (tested with real logins) | same test |
| I | Cost, personal or audit columns reach the BI tool | Column-level grants: ids, codes, status, dates, flags and counts only; no cost, personal, free-text or audit column; cost KPI snapshots are filtered out by `reporting.bi_kpi_cost_free`; writes and base columns outside the grant answer 42501 | `R4ApiTests.RPT24_AC6_*`, `RPT24_AC8_*` |
| E | BI views offered in hosted mode | `register_bi_login` refuses an organization whose deployment mode is not `installed`; the functions are not granted to `ww_app` | `R4ApiTests.RPT24_AC9_GivenHostedOrganization_WhenRegisteringLogin_ThenRefused` |

**Residual (RS8, by ruling):** the BI views are organization-wide; site scope is NOT enforced there.

## 7. Sandbox organizations (PLT-32, D19 revised by A8, RS7)

| | Threat | Control as built | Evidence (tests) |
|---|---|---|---|
| E | A tenant creates or resets a sandbox | Operator realm only (`/api/v1/operator/sandboxes`, `.Operator()`); a tenant administrator is refused; a production template cannot create a sandbox (422) | `R4SandboxTests.PLT32_AC2_*`, `PLT32_AC3_*`; `Run6RoundR4Tests.PLT32_AC3_*` |
| T | A production organization becomes a sandbox or the reverse | `org_kind` is set once at insert; any later change is refused (WW003) | `R4SandboxTests.PLT32_BR49_*`, `PLT32_AC10_*` |
| I | Real tenant data is copied in, or sandbox mail goes out | Only a synthetic seed is loaded; no tenant data is copied. Outbox rows of a sandbox are written `suppressed` and never claimed for delivery | `R4SandboxTests.PLT32_AC5_*` |
| S | A sandbox file is taken for production | Exports and delivered files are named `SANDBOX-<name>` and answered with `X-Ww-Environment: sandbox`; `/auth/me` reports the environment and the staff shell shows a permanent banner | `R4SandboxTests.PLT32_AC6_*`, `PLT32_AC4_*` |
| T | A reset damages append-only records | Reset is a REPLACEMENT: the old sandbox goes through the offboarding states and a new one is provisioned from the same template under a numbered code; nothing is wiped in place | `R4SandboxTests.PLT32_AC10_GivenProductionOrg_WhenRead_ThenProductionAndResetRefused`; `SandboxService.cs` |

## 8. Tenant isolation of the new tables (D22, O1)

Twenty-one tenant tables: M069 `kpi_definition`, `kpi_definition_version`, `kpi_target`, `kpi_snapshot`; M070
`report_budget`; M071 `saved_report`, `report_share`, `dashboard`, `dashboard_tile`, `kpi_alert_rule`,
`kpi_alert_recipient`, `kpi_alert_firing`; M072 `report_schedule`, `report_schedule_recipient`, `report_schedule_run`,
`report_delivery`, `webhook_subscription`, `webhook_event`, `webhook_delivery_log`, `webhook_cursor`,
`onboarding_progress`. Each has a composite key `(org_id, id)` with a UUIDv7 id, foreign keys led by `org_id`, row-level
security enabled and forced with `ww_tenant_isolation`, no DELETE grant for `ww_app` plus `tg_reject_delete` and
`tg_reject_truncate`, a row-version trigger where mutable, and a `SchemaCatalogExtras` entry. Append-only (SELECT and
INSERT only): `kpi_snapshot`, `kpi_alert_firing`, `report_delivery`, `webhook_event`, `webhook_delivery_log`.
`kpi_definition_version` changes only its status columns through a guarded UPDATE (A4). `reporting.bi_login` is
installation-level (not tenant data), forced RLS with an owner-only policy and no grant to any application role.

Evidence: `Run6IsolationR1Tests` to `Run6IsolationR4Tests` (cross-org read, insert 42501, update zero rows, delete refused,
catalog checks, with the NC1_ and NC2_ negative controls per migration); `Run6RoundR1ReportingTests.RPT05_D22_*` (every Run 6
table covered, a planted unnamed table flagged); `Run6RoundR2Tests.Contract2_*`, `Run6RoundR3Tests.Contract7_*`,
`Run6RoundR4Tests.Contract1_*`. Existing isolation tests accept exactly the added `ww_bi_read` policies (K324; no wildcard).
Cross-org guesses on reports, exports, packets, schedules, onboarding and the feed answer 404 or nothing
(`R3CatalogTests.RPT01_AC8_*`, `R4ScheduleTests.RPT03_AC9_*`, `R4OnboardingTests.PLT54_AC9_*`).

## 9. Audit and retention (D21, A2, RS9)

- Every Run 6 event has a three-segment name in `ReportingEvents` (or `OnboardingEvents`, the Platform sandbox constants,
  and the four CO-R6-4 events in their modules) and is listed once in [../audit/event-catalog.md](../audit/event-catalog.md)
  (`Run6RoundR1ReportingTests.Contract1_*`, `Run6RoundR4Tests.Contract_GivenR4Events_*`). Payloads carry ids, counts,
  filters and old and new values; never rows, secrets or a cost value the actor may not see (`reporting.snapshot.recomputed`
  nulls the value then).
- The nightly snapshot job writes no per-row audit (volume); its day marker (`background_job_record` kind `kpi_snapshot`) is
  the heartbeat. Runbook: [kpi-snapshot-catch-up.md](../runbooks/kpi-snapshot-catch-up.md).
- No Run 6 table has a DELETE grant. Record types (system-seed `record_types`): retained (purge false)
  `kpi_definition_version`, `kpi_target`, `kpi_snapshot`, `report_budget`, `report_schedule`, `record_packet`; purge
  supported `report_delivery` (400 days), `webhook_event` (90 days), `webhook_delivery_log` (400 days) - orchestrator
  defaults to confirm. **Residual (RS9, K323):** the three purge-supported tables have no DELETE grant, so the purge itself is
  left to a later owner-run path; rows are kept until then.
- Retired, never deleted: saved reports, dashboards, alert rules, budgets, schedules (DELETE answers 405;
  `R3SavedReportTests.RPT02_AC7_*`, `R3DashboardTests.RPT19_AC7_*`, `R3bServerTests.K320_GivenAlertRule_*`).

## 10. Secrets, logging and egress

- New secret material: webhook signing secrets only (section 5). No password or key is committed.
- Job and stream failures log the organization id and the error type only (`KpiSnapshotJob`, `ReportScheduleJob`,
  `CsvStreamResult`); delivery logs never hold row content.
- No outbound connection is added ([egress.md](egress.md) stands): mail goes through the organization's own server, the
  webhook URL is never called, no PDF engine, no chart library. The only new package is the first-party
  `Microsoft.AspNetCore.OpenApi` 10.0.14 (MIT) with `Microsoft.OpenApi` 2.12.2 (MIT), in-process only
  (`docs/licence-register.md`, `docs/library-currency.md`; `Run6RoundR4Tests.PLT29_AC4_*`).

## 11. Residual risks and owed checks (Tier 2 unless the Orchestrator rules otherwise)

**Owed manual checks (not automated):**

- **K334:** create a webhook subscription in a real browser and confirm the secret is shown once and the list updates.
  Chromium in the E2E run reports the create POST as `requestfailed` (status 0) although the API and proxy logs record 201;
  the E2E watcher allow-lists that one POST.
- **Formula neutralisation, live:** open an exported CSV containing the widened trigger cases (leading LF, space then `=`,
  full-width `＝ ＋ － ＠`) in Microsoft Excel and LibreOffice Calc and confirm each shows as text and no formula runs.
- **Memory at the cap:** export a 50 000-row report and watch the API process memory stay flat while streaming (the unit
  test proves first bytes before the last row is pulled; no load test was run).

**Residual (factual):**

- BI views are organization-wide; site scope is not enforced there (RS8). Hosted mode is not offered.
- Report exports above `reporting.export.queue_rows` (10 000) answer 422 `export_queue_required`; the queued export job of
  D13 was not built (K316, K320; for Owner).
- Work order, request and run-log exports read in pages of 500; a concurrent write may shift a page (K319, Low). Lists whose
  states are derived in code (calibration, inspections, break-ins, planning print) are materialised after the cap check.
- Webhooks: dead-event requeue is not built (pull only; `reporting.webhook.requeued` and `reporting.webhook.event_dead` are
  registered, not written); the subscription `retry_limit` is stored but the pull feed does not use it (K326).
- Sandboxes: no sandbox count limit; `ContactMailer` has no sandbox suppression (K326, Low).
- Packets: rule `reporting.packet.max_total_mb` (200) is declared but not enforced; no rate limit; a failed packet is not
  notified (K327, Low).
- Schedules: no edit route and no "Send now" for a schedule (K327, Low); the schedule job has no manual trigger (K329).
- The migration M073 `override_reason` CHECK is NOT VALID: rows written before it are not re-checked (A6).
- KPI default formulas, thresholds, caps and retention periods are orchestrator defaults to confirm with a practitioner
  (RS12). With one administrator a KPI version cannot be approved; no small-site exception is built (A4).
